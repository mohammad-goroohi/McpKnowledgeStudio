using System.Numerics.Tensors;
using MCPManager.Core.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Tokenizers.DotNet;

namespace MCPManager.Core.Services;

/// <summary>
/// Generates 384-dimensional multilingual embeddings (English + Persian) locally in .NET using ONNX Runtime.
/// Supports automatic download/caching from Hugging Face as well as a custom local model directory.
/// </summary>
public sealed class OnnxEmbeddingService : IDisposable
{
    public const string DefaultModelName = "Xenova/multilingual-e5-small";
    private const string DefaultModelDownloadUrl = "https://huggingface.co/Xenova/multilingual-e5-small/resolve/main/onnx/model_quantized.onnx";
    private const string DefaultTokenizerDownloadUrl = "https://huggingface.co/Xenova/multilingual-e5-small/resolve/main/tokenizer.json";
    private const int MaxSequenceLength = 512;

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly SemaphoreSlim _inferLock = new(1, 1);

    private InferenceSession? _session;
    private Tokenizer? _tokenizer;
    private string? _loadedDirectory;
    private bool _disposed;

    public static string DefaultCacheDirectory
    {
        get
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(appData, "MCPManager", "models", "multilingual-e5-small");
        }
    }

    public bool IsLoaded => _session is not null && _tokenizer is not null;

    public string ResolveModelDirectory(string? customModelDirectory) =>
        string.IsNullOrWhiteSpace(customModelDirectory)
            ? DefaultCacheDirectory
            : customModelDirectory.Trim();

    public (bool Exists, string Directory, string? OnnxPath, string? TokenizerPath) InspectModelFiles(string? customModelDirectory)
    {
        var dir = ResolveModelDirectory(customModelDirectory);
        if (!Directory.Exists(dir))
        {
            return (false, dir, null, null);
        }

        var onnxCandidates = new[]
        {
            Path.Combine(dir, "model_quantized.onnx"),
            Path.Combine(dir, "model.onnx"),
            Path.Combine(dir, "onnx", "model_quantized.onnx"),
            Path.Combine(dir, "onnx", "model.onnx")
        };

        var tokenizerCandidates = new[]
        {
            Path.Combine(dir, "tokenizer.json"),
            Path.Combine(dir, "onnx", "tokenizer.json")
        };

        var onnxPath = onnxCandidates.FirstOrDefault(File.Exists);
        var tokenizerPath = tokenizerCandidates.FirstOrDefault(File.Exists);

        return (onnxPath is not null && tokenizerPath is not null, dir, onnxPath, tokenizerPath);
    }

    public async Task EnsureModelReadyAsync(
        string? customModelDirectory,
        IProgress<(string Status, double Progress)>? progress = null,
        CancellationToken ct = default)
    {
        var inspection = InspectModelFiles(customModelDirectory);
        if (!inspection.Exists)
        {
            if (!string.IsNullOrWhiteSpace(customModelDirectory))
            {
                throw new FileNotFoundException(
                    $"Could not find 'model.onnx' (or 'model_quantized.onnx') and 'tokenizer.json' in '{inspection.Directory}'.");
            }

            await DownloadDefaultModelAsync(inspection.Directory, progress, ct);
            inspection = InspectModelFiles(customModelDirectory);
            if (!inspection.Exists)
            {
                throw new InvalidOperationException("Model download completed, but required ONNX or tokenizer files are missing.");
            }
        }

        await LoadModelAsync(inspection.Directory, inspection.OnnxPath!, inspection.TokenizerPath!, progress, ct);
    }

    private async Task LoadModelAsync(
        string directory,
        string onnxPath,
        string tokenizerPath,
        IProgress<(string Status, double Progress)>? progress,
        CancellationToken ct)
    {
        if (IsLoaded && string.Equals(_loadedDirectory, directory, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await _loadLock.WaitAsync(ct);
        try
        {
            if (IsLoaded && string.Equals(_loadedDirectory, directory, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            progress?.Report(("Loading local ONNX embedding model...", 0.85));

            await Task.Run(() =>
            {
                _session?.Dispose();
                _session = null;
                _tokenizer = null;

                var sessionOptions = new SessionOptions
                {
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
                };

                _session = new InferenceSession(onnxPath, sessionOptions);
                _tokenizer = new Tokenizer(vocabPath: tokenizerPath);
                _loadedDirectory = directory;
            }, ct);

            progress?.Report(("Embedding model ready.", 1.0));
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private static async Task DownloadDefaultModelAsync(
        string targetDirectory,
        IProgress<(string Status, double Progress)>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetDirectory);

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MCPManager/1.0");

        var tokenizerPath = Path.Combine(targetDirectory, "tokenizer.json");
        if (!File.Exists(tokenizerPath))
        {
            progress?.Report(("Downloading multilingual tokenizer...", 0.05));
            await DownloadFileWithProgressAsync(
                http,
                DefaultTokenizerDownloadUrl,
                tokenizerPath,
                p => progress?.Report(("Downloading multilingual tokenizer...", 0.05 + p * 0.15)),
                ct);
        }

        var onnxPath = Path.Combine(targetDirectory, "model_quantized.onnx");
        if (!File.Exists(onnxPath))
        {
            progress?.Report(("Downloading multilingual-e5-small ONNX model (~118 MB)...", 0.20));
            await DownloadFileWithProgressAsync(
                http,
                DefaultModelDownloadUrl,
                onnxPath,
                p => progress?.Report(("Downloading multilingual-e5-small ONNX model...", 0.20 + p * 0.65)),
                ct);
        }
    }

    private static async Task DownloadFileWithProgressAsync(
        HttpClient http,
        string url,
        string destinationPath,
        Action<double> onProgress,
        CancellationToken ct)
    {
        var tempPath = destinationPath + ".downloading";
        if (File.Exists(tempPath)) File.Delete(tempPath);

        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var target = File.Create(tempPath);

        var buffer = new byte[81920];
        long totalRead = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), ct);
            totalRead += read;
            if (totalBytes is > 0)
            {
                onProgress(Math.Clamp((double)totalRead / totalBytes.Value, 0, 1));
            }
        }

        await target.FlushAsync(ct);
        target.Close();
        File.Move(tempPath, destinationPath, overwrite: true);
    }

    public Task<float[]> EmbedPassageAsync(string text, string? customModelDirectory = null, CancellationToken ct = default) =>
        EmbedInternalAsync("passage: " + text, customModelDirectory, ct);

    public Task<float[]> EmbedQueryAsync(string query, string? customModelDirectory = null, CancellationToken ct = default) =>
        EmbedInternalAsync("query: " + query, customModelDirectory, ct);

    private async Task<float[]> EmbedInternalAsync(string prefixedText, string? customModelDirectory, CancellationToken ct)
    {
        await EnsureModelReadyAsync(customModelDirectory, null, ct);

        await _inferLock.WaitAsync(ct);
        try
        {
            if (_session is null || _tokenizer is null)
            {
                throw new InvalidOperationException("ONNX embedding model is not loaded.");
            }

            return await Task.Run(() => RunInference(prefixedText), ct);
        }
        finally
        {
            _inferLock.Release();
        }
    }

    private float[] RunInference(string text)
    {
        var encoded = _tokenizer!.Encode(text);
        var ids = encoded;

        // Truncate cleanly if sequence exceeds model max length (512), preserving final EOS token if present.
        int seqLen = Math.Min(ids.Length, MaxSequenceLength);
        var inputIds = new long[seqLen];
        var attentionMask = new long[seqLen];

        for (int i = 0; i < seqLen; i++)
        {
            inputIds[i] = ids[i];
            attentionMask[i] = 1L;
        }

        if (ids.Length > MaxSequenceLength && seqLen > 1)
        {
            inputIds[seqLen - 1] = ids[^1];
        }

        var dims = new[] { 1, seqLen };
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(inputIds, dims)),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(attentionMask, dims))
        };

        if (_session!.InputMetadata.ContainsKey("token_type_ids"))
        {
            var tokenTypeIds = new long[seqLen];
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(tokenTypeIds, dims)));
        }

        using var results = _session.Run(inputs);
        var outputTensor = results.First().AsTensor<float>();

        // Output shape is typically [1, seqLen, hiddenSize] (384)
        var shape = outputTensor.Dimensions;
        if (shape.Length == 2)
        {
            int hidden = shape[1];
            var vec = new float[hidden];
            for (int h = 0; h < hidden; h++) vec[h] = outputTensor[0, h];
            NormalizeL2(vec);
            return vec;
        }

        int hiddenSize = shape[2];
        var pooled = new float[hiddenSize];
        float maskSum = 0;

        for (int t = 0; t < seqLen; t++)
        {
            float mask = attentionMask[t];
            if (mask <= 0) continue;
            maskSum += mask;
            for (int h = 0; h < hiddenSize; h++)
            {
                pooled[h] += outputTensor[0, t, h] * mask;
            }
        }

        if (maskSum > 0)
        {
            for (int h = 0; h < hiddenSize; h++)
            {
                pooled[h] /= maskSum;
            }
        }

        NormalizeL2(pooled);
        return pooled;
    }

    private static void NormalizeL2(float[] vector)
    {
        float norm = TensorPrimitives.Norm(vector);
        if (norm > 1e-12f)
        {
            TensorPrimitives.Divide(vector, norm, vector);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session?.Dispose();
        _loadLock.Dispose();
        _inferLock.Dispose();
    }
}
