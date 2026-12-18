using System.Diagnostics;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using Rosterithm.Application.AI;
using Rosterithm.Application.Settings;

namespace Rosterithm.AI.Inference;

/// <summary>
/// Single process-wide LLamaSharp runtime. One LLamaWeights instance is loaded at a time,
/// all generation (including warm-up) is serialized through one gate, and cancellation is
/// forwarded to the inference loop via CancellationToken.
/// </summary>
public sealed class LlamaInferenceEngine : IInferenceEngine, IDisposable
{
    private const int FullGpuLayers = 99;
    private const int BatchSize = 512;

    private readonly AppSettingsService _settings;
    private readonly SemaphoreSlim _inferGate = new(1, 1);
    private readonly object _nativeLock = new();
    private readonly List<string> _nativeLoadedMessages = [];

    private LLamaWeights? _weights;
    private ModelParams? _modelParams;
    private string? _loadedKey;
    private string _backendLabel = "CPU";
    private bool _nativeInitialized;
    private bool _vulkanNativeLoaded;
    private CancellationTokenSource? _warmupCts;
    private InferenceEngineStatus _status;
    private bool _disposed;

    public LlamaInferenceEngine(AppSettingsService settings)
    {
        _settings = settings;
        _status = string.IsNullOrWhiteSpace(settings.Current.ModelPath)
            ? InferenceEngineStatus.NotConfigured
            : InferenceEngineStatus.NotLoaded;
    }

    public InferenceEngineStatus Status => _status;

    public event EventHandler<InferenceEngineStatus>? StatusChanged;

    public async Task EnsureLoadedAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _inferGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureLoadedCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _inferGate.Release();
        }
    }

    public async Task<InferenceResponse> GenerateAsync(
        InferenceRequest request,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfDisposed();

        // A pending warm-up must not delay a real request: cancel it before waiting for the gate.
        _warmupCts?.Cancel();

        await _inferGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await EnsureLoadedCoreAsync(cancellationToken).ConfigureAwait(false);
            // Loading started a warm-up; this request supersedes it.
            _warmupCts?.Cancel();

            var weights = _weights ?? throw new AiInferenceException(AiInferenceErrorCode.ModelNotConfigured);
            var modelParams = _modelParams ?? throw new AiInferenceException(AiInferenceErrorCode.ModelNotConfigured);
            var contextSize = (int)Math.Max(512, modelParams.ContextSize ?? 8192);
            var maxTokens = Math.Clamp(request.MaxTokens, 1, Math.Max(64, contextSize / 2));

            var stopwatch = Stopwatch.StartNew();
            var text = await GenerateCoreAsync(
                    weights,
                    modelParams,
                    BuildChatPrompt(request.SystemPrompt, request.UserPrompt),
                    string.IsNullOrWhiteSpace(request.Grammar) ? null : request.Grammar,
                    maxTokens,
                    cancellationToken
                )
                .ConfigureAwait(false);
            stopwatch.Stop();

            return new InferenceResponse(text.Trim(), _backendLabel, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AiInferenceException)
        {
            throw;
        }
        finally
        {
            _inferGate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _warmupCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed.
        }

        _warmupCts?.Dispose();
        _warmupCts = null;

        // Avoid blocking the UI thread if an inference is still unwinding; disposal of weights
        // happens under the gate when it becomes available.
        if (_inferGate.Wait(TimeSpan.FromSeconds(5)))
        {
            try
            {
                DisposeWeights();
            }
            finally
            {
                _inferGate.Release();
            }
        }

        _inferGate.Dispose();
    }

    private async Task EnsureLoadedCoreAsync(CancellationToken cancellationToken)
    {
        var settings = _settings.Current;
        if (string.IsNullOrWhiteSpace(settings.ModelPath))
        {
            _warmupCts?.Cancel();
            DisposeWeights();
            _loadedKey = null;
            SetStatus(new InferenceEngineStatus(InferenceEngineState.NotConfigured));
            throw new AiInferenceException(AiInferenceErrorCode.ModelNotConfigured);
        }

        var path = settings.ModelPath;
        if (!File.Exists(path))
        {
            SetStatus(new InferenceEngineStatus(InferenceEngineState.Failed, Detail: "model_file_missing"));
            throw new AiInferenceException(AiInferenceErrorCode.ModelNotFound, path);
        }

        EnsureNativeInitialized();

        var backend = ResolveBackend(settings.Backend);
        var key = $"{path}|{settings.ContextSize}|{settings.Threads}|{(backend == "Vulkan" ? FullGpuLayers : 0)}";
        if (_weights is not null && string.Equals(_loadedKey, key, StringComparison.Ordinal))
        {
            return;
        }

        _warmupCts?.Cancel();
        SetStatus(new InferenceEngineStatus(InferenceEngineState.Loading, backend));

        DisposeWeights();
        _loadedKey = null;

        var modelParams = new ModelParams(path)
        {
            ContextSize = (uint)Math.Clamp(settings.ContextSize, 512, 32768),
            GpuLayerCount = backend == "Vulkan" ? FullGpuLayers : 0,
            Threads = Math.Clamp(settings.Threads, 1, 512),
            BatchThreads = Math.Clamp(settings.Threads, 1, 512),
            BatchSize = BatchSize,
            UBatchSize = BatchSize,
            SeqMax = 1,
            PoolingType = LLamaPoolingType.Unspecified,
        };

        LLamaWeights weights;
        try
        {
            weights = await LLamaWeights.LoadFromFileAsync(modelParams, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            SetStatus(
                new InferenceEngineStatus(
                    string.IsNullOrWhiteSpace(_settings.Current.ModelPath)
                        ? InferenceEngineState.NotConfigured
                        : InferenceEngineState.NotLoaded,
                    backend
                )
            );
            throw;
        }
        catch (Exception ex)
        {
            var errorCode = IsOutOfMemory(ex) ? AiInferenceErrorCode.OutOfMemory : AiInferenceErrorCode.ModelLoadFailed;
            var detail = errorCode == AiInferenceErrorCode.OutOfMemory ? "out_of_memory" : ex.GetType().Name;
            SetStatus(new InferenceEngineStatus(InferenceEngineState.Failed, backend, detail));
            throw new AiInferenceException(errorCode, ex.Message, ex);
        }

        cancellationToken.ThrowIfCancellationRequested();

        _weights = weights;
        _modelParams = modelParams;
        _loadedKey = key;
        _backendLabel = backend;

        SetStatus(new InferenceEngineStatus(InferenceEngineState.WarmingUp, backend));
        StartWarmup(weights, modelParams, backend);
    }

    private string ResolveBackend(InferenceBackendPreference preference)
    {
        if (preference == InferenceBackendPreference.Cpu)
        {
            return "CPU";
        }

        return _vulkanNativeLoaded ? "Vulkan" : "CPU";
    }

    private void EnsureNativeInitialized()
    {
        lock (_nativeLock)
        {
            if (_nativeInitialized)
            {
                return;
            }

            NativeLibraryConfig
                .All.WithCuda(false)
                .WithVulkan(true)
                .WithAutoFallback(true)
                .WithLogCallback(
                    (level, message) =>
                    {
                        var line = (message ?? string.Empty).Trim();
                        if (line.Contains("Successfully loaded", StringComparison.OrdinalIgnoreCase))
                        {
                            lock (_nativeLoadedMessages)
                            {
                                _nativeLoadedMessages.Add(line);
                            }
                        }
                    }
                );

            try
            {
                NativeApi.llama_empty_call();
            }
            catch (Exception ex)
            {
                _nativeInitialized = true;
                SetStatus(
                    new InferenceEngineStatus(
                        InferenceEngineState.Failed,
                        Detail: IsOutOfMemory(ex) ? "out_of_memory" : "native_load_failed"
                    )
                );
                throw new AiInferenceException(
                    IsOutOfMemory(ex) ? AiInferenceErrorCode.OutOfMemory : AiInferenceErrorCode.NativeLoadFailed,
                    ex.Message,
                    ex
                );
            }

            lock (_nativeLoadedMessages)
            {
                _vulkanNativeLoaded = _nativeLoadedMessages.Any(line =>
                    line.Contains("ggml-vulkan", StringComparison.OrdinalIgnoreCase)
                );
            }

            _nativeInitialized = true;
        }
    }

    private void StartWarmup(LLamaWeights weights, ModelParams modelParams, string backend)
    {
        _warmupCts?.Dispose();
        var cts = new CancellationTokenSource();
        _warmupCts = cts;
        _ = Task.Run(() => RunWarmupAsync(weights, modelParams, backend, cts));
    }

    private async Task RunWarmupAsync(
        LLamaWeights weights,
        ModelParams modelParams,
        string backend,
        CancellationTokenSource cts
    )
    {
        var token = cts.Token;
        try
        {
            await _inferGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (token.IsCancellationRequested || !ReferenceEquals(_weights, weights))
                {
                    return;
                }

                await GenerateCoreAsync(
                        weights,
                        modelParams,
                        BuildChatPrompt("You are a concise assistant.", "Reply with one word: ready."),
                        grammar: null,
                        maxTokens: 4,
                        token
                    )
                    .ConfigureAwait(false);
            }
            finally
            {
                _inferGate.Release();
            }

            if (!token.IsCancellationRequested && ReferenceEquals(_weights, weights))
            {
                SetStatus(new InferenceEngineStatus(InferenceEngineState.Ready, backend));
            }
        }
        catch (OperationCanceledException)
        {
            // Warm-up was superseded by a real request, a reload, or shutdown.
        }
        catch (Exception)
        {
            // The weights are loaded; a failed warm-up is not fatal. The next real request reports errors.
            if (!token.IsCancellationRequested && ReferenceEquals(_weights, weights))
            {
                SetStatus(new InferenceEngineStatus(InferenceEngineState.Ready, backend, "warmup_failed"));
            }
        }
    }

    private static async Task<string> GenerateCoreAsync(
        LLamaWeights weights,
        ModelParams modelParams,
        string prompt,
        string? grammar,
        int maxTokens,
        CancellationToken cancellationToken
    )
    {
        using var pipeline = new DefaultSamplingPipeline
        {
            Temperature = 0.0f,
            TopK = 1,
            TopP = 1.0f,
            MinP = 0.0f,
            RepeatPenalty = 1.05f,
            Seed = 42,
            Grammar = grammar is null ? null : new Grammar(grammar, "root"),
            GrammarOptimization = DefaultSamplingPipeline.GrammarOptimizationMode.Extended,
        };
        var inferenceParams = new InferenceParams
        {
            MaxTokens = maxTokens,
            SamplingPipeline = pipeline,
            // Qwen3.5 stops at the next chat-template boundary; generation stays inside the assistant turn.
            AntiPrompts = ["<|im_end|>"],
        };

        var executor = new StatelessExecutor(weights, modelParams) { ApplyTemplate = false };

        var text = new StringBuilder();
        try
        {
            await foreach (
                var piece in executor.InferAsync(prompt, inferenceParams, cancellationToken).ConfigureAwait(false)
            )
            {
                text.Append(piece);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var errorCode =
                IsOutOfMemory(ex) ? AiInferenceErrorCode.OutOfMemory
                : IsContextOverflow(ex) ? AiInferenceErrorCode.ContextOverflow
                : AiInferenceErrorCode.GenerationFailed;
            throw new AiInferenceException(errorCode, ex.Message, ex);
        }

        // LLamaSharp's StatelessExecutor exits its token loop silently when cancellation is
        // observed between tokens. Surface cancellation as an exception so callers never treat
        // a truncated response as a completed one.
        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        return text.ToString();
    }

    private static string BuildChatPrompt(string system, string user)
    {
        // Qwen3.5 chat template with the reasoning block closed in advance.
        return "<|im_start|>system\n"
            + system
            + "<|im_end|>\n"
            + "<|im_start|>user\n"
            + user
            + "<|im_end|>\n"
            + "<|im_start|>assistant\n thinking\n\n</think>\n\n";
    }

    private static bool IsOutOfMemory(Exception ex)
    {
        if (ex is OutOfMemoryException)
        {
            return true;
        }

        var message = ex.Message ?? string.Empty;
        return message.Contains("out of memory", StringComparison.OrdinalIgnoreCase)
            || message.Contains("failed to allocate", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unable to allocate", StringComparison.OrdinalIgnoreCase)
            || message.Contains("alloc failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("cannot allocate", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsContextOverflow(Exception ex)
    {
        var message = ex.Message ?? string.Empty;
        return ex.GetType().Name.Contains("ContextOverflow", StringComparison.OrdinalIgnoreCase)
            || message.Contains("context", StringComparison.OrdinalIgnoreCase)
                && (
                    message.Contains("overflow", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("too large", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("exceeds", StringComparison.OrdinalIgnoreCase)
                );
    }

    private void DisposeWeights()
    {
        var weights = _weights;
        _weights = null;
        _modelParams = null;
        weights?.Dispose();
    }

    private void SetStatus(InferenceEngineStatus status)
    {
        _status = status;
        var handlers = StatusChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<InferenceEngineStatus>>())
        {
            try
            {
                handler(this, status);
            }
            catch
            {
                // Status listeners must never break inference.
            }
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(LlamaInferenceEngine));
        }
    }
}
