using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShuffleManager
{
    internal enum JobState { Waiting, Running, Done, Failed, Cancelled }

    internal sealed class Job
    {
        public string Title { get; set; }
        public string Stage { get; set; } = "Waiting";
        public double Progress { get; set; } = -1;
        public JobState State { get; set; }
        public string Error { get; set; }
        /// <summary>True for jobs that change the iPod (the database is saved when such jobs finish).</summary>
        public bool TouchesDevice { get; set; }
        public Func<Job, CancellationToken, Task> Work { get; set; }
        public DateTime Finished { get; set; }
        public object Tag { get; set; }

        public void Report(string stage, double fraction) { Stage = stage; Progress = fraction; }
    }

    /// <summary>
    /// Runs jobs one at a time on a background thread (USB 2.0 copies don't benefit from parallelism, and
    /// sequential work keeps the iPod database consistent). Raises Changed for the UI and Drained when idle.
    /// </summary>
    internal sealed class JobQueue
    {
        private readonly List<Job> _jobs = new List<Job>();
        private readonly object _lock = new object();
        private CancellationTokenSource _cts = new CancellationTokenSource();
        private bool _running;

        public event Action Changed;
        /// <summary>Raised on the worker thread when the queue runs empty. Argument: any device job ran.</summary>
        public event Action<bool> Drained;

        public IReadOnlyList<Job> Snapshot() { lock (_lock) return _jobs.ToList(); }
        public bool IsBusy { get { lock (_lock) return _running; } }
        public int Pending { get { lock (_lock) return _jobs.Count(j => j.State == JobState.Waiting || j.State == JobState.Running); } }

        public void Add(Job job)
        {
            lock (_lock)
            {
                _jobs.Add(job);
                // Keep the list short: forget finished jobs older than the last 30.
                var old = _jobs.Where(j => j.State >= JobState.Done).OrderByDescending(j => j.Finished).Skip(30).ToList();
                foreach (var o in old) _jobs.Remove(o);
                if (!_running) { _running = true; Task.Run(Loop); }
            }
            Changed?.Invoke();
        }

        public void CancelAll()
        {
            _cts.Cancel();
            _cts = new CancellationTokenSource();
        }

        public void ClearFinished()
        {
            lock (_lock) _jobs.RemoveAll(j => j.State >= JobState.Done);
            Changed?.Invoke();
        }

        private async Task Loop()
        {
            bool deviceTouched = false;
            while (true)
            {
                Job job;
                CancellationToken ct;
                lock (_lock)
                {
                    job = _jobs.FirstOrDefault(j => j.State == JobState.Waiting);
                    if (job == null)
                    {
                        _running = false;
                        break;
                    }
                    job.State = JobState.Running;
                    ct = _cts.Token;
                }
                Changed?.Invoke();
                try
                {
                    ct.ThrowIfCancellationRequested();
                    await job.Work(job, ct).ConfigureAwait(false);
                    job.State = JobState.Done;
                    job.Stage = "Done";
                    job.Progress = 1;
                    if (job.TouchesDevice) deviceTouched = true;
                }
                catch (OperationCanceledException)
                {
                    job.State = JobState.Cancelled;
                    job.Stage = "Cancelled";
                }
                catch (Exception ex)
                {
                    job.State = JobState.Failed;
                    job.Error = ex.Message;
                    job.Stage = ex.Message;
                }
                job.Finished = DateTime.Now;
                Changed?.Invoke();
            }
            try { Drained?.Invoke(deviceTouched); } catch { }
            Changed?.Invoke();
        }
    }
}
