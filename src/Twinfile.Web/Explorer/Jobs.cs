using System.Collections.Concurrent;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Web.Explorer;

public sealed record JobConflict(int Question, string Name, long SourceSize, DateTime SourceTime, long TargetSize, DateTime TargetTime);

/// <summary>Stav úlohy pro prohlížeč.</summary>
public sealed record JobState(int Id, string Title, string State, CopyProgress? Progress, JobConflict? Conflict, int Done, int Skipped, IReadOnlyList<OperationError> Errors, string? Error);

/// <summary>Kopírování a mazání běží na serveru, takže zavření stránky ho nepřeruší.</summary>
public sealed class Jobs(IHostApplicationLifetime lifetime, Servers servers) : IDisposable
{
    private const int MaxErrors = 200;

    private static readonly TimeSpan KeepFinished = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<int, Job> _jobs = new();

    private int _lastId;

    private sealed class Job(int id, string title, CancellationToken stopping) : IProgress<CopyProgress>
    {
        private readonly Lock _lock = new();
        private CopyProgress? _progress;
        private (JobConflict Conflict, TaskCompletionSource<ConflictDecision> Answer)? _question;
        private OperationResult? _result;
        private string? _error;
        private int _lastQuestion;
        private string _state = "running";

        public CancellationTokenSource Cancel { get; } = CancellationTokenSource.CreateLinkedTokenSource(stopping);

        public DateTime? Finished { get; private set; }

        public void Report(CopyProgress value)
        {
            lock (_lock)
            {
                _progress = value;
            }
        }

        public async Task<ConflictDecision> AskAsync(FileEntry source, FileEntry target, CancellationToken ct)
        {
            TaskCompletionSource<ConflictDecision> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                _question = (new JobConflict(++_lastQuestion, target.Name, source.Size, source.ModifiedUtc, target.Size, target.ModifiedUtc), answer);
            }
            try
            {
                return await answer.Task.WaitAsync(ct);
            }
            finally
            {
                lock (_lock)
                {
                    _question = null;
                }
            }
        }

        /// <summary>Odpověď na dotaz, který už neplatí, se zahodí; mohla by jinak přepsat jiný soubor.</summary>
        public bool Answer(int question, ConflictDecision decision)
        {
            lock (_lock)
            {
                return _question?.Conflict.Question == question && _question.Value.Answer.TrySetResult(decision);
            }
        }

        public void Finish(string state, OperationResult? result, string? error)
        {
            lock (_lock)
            {
                (_state, _result, _error, Finished) = (state, result, error, DateTime.UtcNow);
            }
        }

        public JobState Snapshot()
        {
            lock (_lock)
            {
                return new JobState(id, title, _question != null ? "asking" : _state, _progress, _question?.Conflict,
                    _result?.FilesDone ?? 0, _result?.Skipped ?? 0, [.. (_result?.Errors ?? []).Take(MaxErrors)], _error);
            }
        }
    }

    public int Start(string title, Func<IProgress<CopyProgress>, Func<FileEntry, FileEntry, CancellationToken, Task<ConflictDecision>>, CancellationToken, Task<OperationResult>> work, params IReadOnlyList<IFileSystem> uses)
    {
        int id = Interlocked.Increment(ref _lastId);
        Job job = new(id, title, lifetime.ApplicationStopping);
        _jobs[id] = job;
        Servers.Work lease = servers.Use(title, job.Cancel.Token, uses);
        _ = Task.Run(async () =>
        {
            using Servers.Work working = lease;
            try
            {
                OperationResult result = await work(job, job.AskAsync, working.Token);
                job.Finish(result.Errors.Count > 0 ? "failed" : "done", result, null);
            }
            catch (OperationCanceledException)
            {
                job.Finish("cancelled", null, null);
            }
            catch (Exception ex)
            {
                job.Finish("failed", null, ex.Message);
            }
        });
        return id;
    }

    public IReadOnlyList<JobState> All()
    {
        foreach ((int id, Job job) in _jobs)
        {
            if (job.Finished < DateTime.UtcNow - KeepFinished)
            {
                Remove(id);
            }
        }
        return [.. _jobs.OrderBy(j => j.Key).Select(j => j.Value.Snapshot())];
    }

    public bool Answer(int id, int question, ConflictDecision decision) => _jobs.TryGetValue(id, out Job? job) && job.Answer(question, decision);

    /// <summary>Běžící úlohu zruší, hotovou odebere ze seznamu.</summary>
    public void Close(int id)
    {
        if (!_jobs.TryGetValue(id, out Job? job))
        {
            return;
        }
        if (job.Finished == null)
        {
            job.Cancel.Cancel();
        }
        else
        {
            Remove(id);
        }
    }

    private void Remove(int id)
    {
        if (_jobs.TryRemove(id, out Job? job))
        {
            job.Cancel.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (Job job in _jobs.Values)
        {
            job.Cancel.Cancel();
        }
    }
}
