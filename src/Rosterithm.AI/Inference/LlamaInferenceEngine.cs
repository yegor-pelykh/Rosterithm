using System.Diagnostics;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using Rosterithm.Application.AI;
using Rosterithm.Application.Settings;

namespace Rosterithm.AI.Inference;

public sealed class LlamaInferenceEngine : IInferenceEngine, IDisposable
{
    private const int FullGpuLayers = 99;
    private const int BatchSize = 512;
    private const int OutputSafetyMargin = 8;
    private const int MinOutputTokenReserve = 32;

    private readonly AppSettingsService _settings;
    private readonly SemaphoreSlim _inferGate = new(1, 1);
    private readonly object _nativeLock = new();
    private readonly object _configurationLock = new();
    private readonly List<string> _nativeLoadedMessages = [];

    private LLamaWeights? _weights;
    private ModelParams? _modelParams;
    private string? _loadedKey;
    private string _backendLabel = "CPU";
    private bool _nativeInitialized;
    private bool _vulkanNativeLoaded;
    private CancellationTokenSource? _warmupCts;
    private InferenceEngineStatus _status;
    private string _configurationSignature;
    private int _configurationVersion;
    private bool _disposed;

    public LlamaInferenceEngine(AppSettingsService settings)
    {
        _settings = settings;
        _configurationSignature = BuildConfigurationSignature(settings.Current);
        _status = CreateIdleStatus(settings.Current);
        _settings.SettingsChanged += OnSettingsChanged;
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
            await Task.Run(() => EnsureLoadedCoreAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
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

        CancelWarmup();

        await _inferGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            return await Task.Run(
                    async () =>
                    {
                        ThrowIfDisposed();
                        await EnsureLoadedCoreAsync(cancellationToken).ConfigureAwait(false);
                        CancelWarmup();
                        if (_status.State != InferenceEngineState.Ready)
                        {
                            SetStatus(new InferenceEngineStatus(InferenceEngineState.Ready, _backendLabel));
                        }

                        var weights = _weights
                            ?? throw new AiInferenceException(AiInferenceErrorCode.ModelNotConfigured);
                        var modelParams = _modelParams
                            ?? throw new AiInferenceException(AiInferenceErrorCode.ModelNotConfigured);
                        var contextSize = (int)
                            Math.Max(
                                AppSettingsPolicy.MinContextSize,
                                modelParams.ContextSize ?? AppSettingsPolicy.DefaultContextSize
                            );
                        var prompt = BuildChatPrompt(request.SystemPrompt, request.UserPrompt);
                        var promptTokens = weights
                            .Tokenize(prompt, add_bos: true, special: true, Encoding.UTF8)
                            .Count();
                        var availableTokens = contextSize - promptTokens - OutputSafetyMargin;
                        if (availableTokens < MinOutputTokenReserve)
                        {
                            throw new AiInferenceException(
                                AiInferenceErrorCode.ContextOverflow,
                                $"prompt_tokens={promptTokens}, context={contextSize}"
                            );
                        }

                        var maxTokens = Math.Min(
                            Math.Clamp(request.MaxTokens, 1, Math.Max(64, contextSize / 2)),
                            availableTokens
                        );

                        var stopwatch = Stopwatch.StartNew();
                        var text = await GenerateCoreAsync(
                                weights,
                                modelParams,
                                prompt,
                                string.IsNullOrWhiteSpace(request.Grammar) ? null : request.Grammar,
                                maxTokens,
                                cancellationToken
                            )
                            .ConfigureAwait(false);
                        stopwatch.Stop();

                        return new InferenceResponse(text.Trim(), _backendLabel, stopwatch.ElapsedMilliseconds);
                    },
                    cancellationToken
                )
                .ConfigureAwait(false);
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
        _settings.SettingsChanged -= OnSettingsChanged;
        CancelWarmup();
        _warmupCts = null;

        if (_inferGate.Wait(TimeSpan.FromSeconds(5)))
        {
            try
            {
                DisposeWeights();
            }
            finally
            {
                _inferGate.Release();
                _inferGate.Dispose();
            }

            return;
        }

        _ = Task.Run(async () =>
        {
            await _inferGate.WaitAsync().ConfigureAwait(false);
            try
            {
                DisposeWeights();
            }
            finally
            {
                _inferGate.Release();
                _inferGate.Dispose();
            }
        });
    }

    private async Task EnsureLoadedCoreAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var configurationVersion = Volatile.Read(ref _configurationVersion);
            var settings = _settings.Current;
            if (string.IsNullOrWhiteSpace(settings.ModelPath))
            {
                CancelWarmup();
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

            CancelWarmup();
            SetStatus(new InferenceEngineStatus(InferenceEngineState.Loading, backend));

            DisposeWeights();
            _loadedKey = null;

            var modelParams = new ModelParams(path)
            {
                ContextSize = (uint)
                    Math.Clamp(
                        settings.ContextSize,
                        AppSettingsPolicy.MinContextSize,
                        AppSettingsPolicy.MaxContextSize
                    ),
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
                weights = await RunOnLowPriorityThreadAsync(
                        () =>
                        {
                            var loaded = LLamaWeights.LoadFromFile(modelParams);
                            if (cancellationToken.IsCancellationRequested)
                            {
                                loaded.Dispose();
                                cancellationToken.ThrowIfCancellationRequested();
                            }

                            return loaded;
                        },
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (Volatile.Read(ref _configurationVersion) == configurationVersion)
                {
                    SetStatus(new InferenceEngineStatus(CreateIdleState(_settings.Current), backend));
                }

                throw;
            }
            catch (Exception ex)
            {
                if (Volatile.Read(ref _configurationVersion) != configurationVersion)
                {
                    continue;
                }

                var errorCode = IsOutOfMemory(ex)
                    ? AiInferenceErrorCode.OutOfMemory
                    : AiInferenceErrorCode.ModelLoadFailed;
                var detail = errorCode == AiInferenceErrorCode.OutOfMemory ? "out_of_memory" : ex.GetType().Name;
                SetStatus(new InferenceEngineStatus(InferenceEngineState.Failed, backend, detail));
                throw new AiInferenceException(errorCode, ex.Message, ex);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                weights.Dispose();
                if (Volatile.Read(ref _configurationVersion) == configurationVersion)
                {
                    SetStatus(new InferenceEngineStatus(CreateIdleState(_settings.Current), backend));
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            lock (_configurationLock)
            {
                if (Volatile.Read(ref _configurationVersion) != configurationVersion)
                {
                    weights.Dispose();
                    continue;
                }

                _weights = weights;
                _modelParams = modelParams;
                _loadedKey = key;
                _backendLabel = backend;

                SetStatus(new InferenceEngineStatus(InferenceEngineState.WarmingUp, backend));
                StartWarmup(weights, modelParams, backend, configurationVersion);
                return;
            }
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        lock (_configurationLock)
        {
            if (_disposed)
            {
                return;
            }

            var signature = BuildConfigurationSignature(settings);
            if (string.Equals(signature, _configurationSignature, StringComparison.Ordinal))
            {
                return;
            }

            _configurationSignature = signature;
            Interlocked.Increment(ref _configurationVersion);
            CancelWarmup();
            _loadedKey = null;
            if (_inferGate.Wait(0))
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

            SetStatus(CreateIdleStatus(settings));
        }
    }

    private static InferenceEngineStatus CreateIdleStatus(AppSettings settings)
    {
        return new InferenceEngineStatus(CreateIdleState(settings));
    }

    private static InferenceEngineState CreateIdleState(AppSettings settings)
    {
        return string.IsNullOrWhiteSpace(settings.ModelPath)
            ? InferenceEngineState.NotConfigured
            : InferenceEngineState.NotLoaded;
    }

    private static string BuildConfigurationSignature(AppSettings settings)
    {
        return $"{settings.ModelPath ?? string.Empty}|{settings.ContextSize}|{settings.Threads}|{settings.Backend}";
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

    private void StartWarmup(LLamaWeights weights, ModelParams modelParams, string backend, int configurationVersion)
    {
        CancelWarmup();
        var cts = new CancellationTokenSource();
        _warmupCts = cts;
        _ = Task.Run(() => RunWarmupAsync(weights, modelParams, backend, configurationVersion, cts));
    }

    private void CancelWarmup()
    {
        try
        {
            _warmupCts?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    private async Task RunWarmupAsync(
        LLamaWeights weights,
        ModelParams modelParams,
        string backend,
        int configurationVersion,
        CancellationTokenSource cts
    )
    {
        var token = cts.Token;
        try
        {
            await _inferGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (
                    token.IsCancellationRequested
                    || !ReferenceEquals(_weights, weights)
                    || Volatile.Read(ref _configurationVersion) != configurationVersion
                )
                {
                    return;
                }

                var originalThreads = modelParams.Threads;
                var originalBatchThreads = modelParams.BatchThreads;
                var warmupThreads = Math.Max(
                    1,
                    Math.Min(originalThreads ?? 2, Math.Min(2, Math.Max(1, Environment.ProcessorCount - 1)))
                );
                modelParams.Threads = warmupThreads;
                modelParams.BatchThreads = warmupThreads;
                try
                {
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
                    modelParams.Threads = originalThreads;
                    modelParams.BatchThreads = originalBatchThreads;
                }
            }
            finally
            {
                _inferGate.Release();
            }

            SetReadyStatusIfCurrent(weights, backend, configurationVersion, token, detail: null);
        }
        catch (OperationCanceledException)
        {
            SetReadyAfterWarmupCancellation(weights, backend, configurationVersion);
        }
        catch (Exception)
        {
            SetReadyStatusIfCurrent(weights, backend, configurationVersion, token, "warmup_failed");
        }
    }

    private void SetReadyAfterWarmupCancellation(LLamaWeights weights, string backend, int configurationVersion)
    {
        lock (_configurationLock)
        {
            if (
                !_disposed
                && ReferenceEquals(_weights, weights)
                && Volatile.Read(ref _configurationVersion) == configurationVersion
                && _modelParams is not null
            )
            {
                SetStatus(new InferenceEngineStatus(InferenceEngineState.Ready, backend));
            }
        }
    }

    private void SetReadyStatusIfCurrent(
        LLamaWeights weights,
        string backend,
        int configurationVersion,
        CancellationToken token,
        string? detail
    )
    {
        lock (_configurationLock)
        {
            if (
                !_disposed
                && !token.IsCancellationRequested
                && ReferenceEquals(_weights, weights)
                && Volatile.Read(ref _configurationVersion) == configurationVersion
            )
            {
                SetStatus(new InferenceEngineStatus(InferenceEngineState.Ready, backend, detail));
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

        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        return text.ToString();
    }

    private static string BuildChatPrompt(string system, string user)
    {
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
            || message.Contains("NoKvSlot", StringComparison.OrdinalIgnoreCase)
            || message.Contains("kv slot", StringComparison.OrdinalIgnoreCase)
            || message.Contains("kv cache", StringComparison.OrdinalIgnoreCase)
            || message.Contains("context", StringComparison.OrdinalIgnoreCase)
                && (
                    message.Contains("overflow", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("too large", StringComparison.OrdinalIgnoreCase)
                    || message.Contains("exceeds", StringComparison.OrdinalIgnoreCase)
                );
    }

    private static Task<T> RunOnLowPriorityThreadAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                completion.TrySetResult(action());
            }
            catch (OperationCanceledException ex)
            {
                completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Rosterithm model loader",
            Priority = ThreadPriority.BelowNormal,
        };
        thread.Start();
        return completion.Task;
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
            catch { }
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
