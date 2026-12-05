using Microsoft.UI.Xaml;

namespace MoveIt;

// "Keep updating in the background": one engine for the app updater page and the driver (maker apps) page.
// The job is run by Move It itself, not by the page, so closing the page does not stop it. The Windows notification shows the progress
// and a last notification says done or failed. It uses the same winget runner (RunWingetUpdate) and the same log (update-log.txt) as the pages.
// Only one background job runs at a time. It never changes anything by itself: the person pressed Update first and said Continue to the winget terms.
public sealed partial class MainWindow
{
    sealed record BgJob(string Name, string Id, bool Install);
    sealed record BgResult(BgJob Job, bool Ok, bool Cancelled, string Message);

    static bool bgBusy;
    static CancellationTokenSource? bgCts;
    static string bgStatus = "";   // one line for the pages: what the background job does right now

    static void StopBackground() { try { bgCts?.Cancel(); } catch { } }

    /// <summary>Runs the jobs one after another. mirror(text, fraction) lets a page that is still open show the same live text.
    /// Returns null when another background job is already running.</summary>
    static async Task<List<BgResult>?> RunBackground(string heading, List<BgJob> jobs, Action<BgJob, string, double?>? mirror = null)
    {
        if (bgBusy || jobs.Count == 0) return null;
        bgBusy = true; bgCts = new CancellationTokenSource();
        var cts = bgCts; var ct = cts.Token;
        var results = new List<BgResult>();
        UpdLog($"==== background job: {heading}, {jobs.Count} item(s) ====");
        try
        {
            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                if (ct.IsCancellationRequested) break;
                string title = jobs.Count > 1 ? $"{heading} {job.Name} ({i + 1} of {jobs.Count})" : $"{heading} {job.Name}";
                bgStatus = $"{job.Name}: starting";
                Toasts.Progress(title, 0, "", "Starting");
                BgResult res;
                try
                {
                    var r = await RunWingetUpdate(job.Id, ct, (text, frac) =>
                    {
                        bgStatus = $"{job.Name}: {text}";
                        Toasts.Progress(title, frac ?? 0, frac is double pf ? (int)Math.Round(pf * 100) + "%" : "", text);
                        try { mirror?.Invoke(job, text, frac); } catch { }
                    }, job.Install);
                    res = new BgResult(job, r.Ok, false, r.Message);
                }
                catch (OperationCanceledException) { res = new BgResult(job, false, true, "Cancelled"); }
                catch (System.ComponentModel.Win32Exception) { res = new BgResult(job, false, false, "winget was not found on this PC. Install 'App Installer' from the Microsoft Store."); UpdLog("winget not found (background)"); }
                catch (Exception ex) { res = new BgResult(job, false, false, "Update could not start: " + ex.Message); UpdLog("background error: " + ex); }
                results.Add(res);
                try { mirror?.Invoke(job, res.Message, res.Ok ? 1.0 : null); } catch { }
                if (res.Cancelled) break;
                if (res.Message.StartsWith("winget was not found", StringComparison.Ordinal)) break;
            }
        }
        finally
        {
            bgBusy = false; bgCts = null; cts.Dispose();
            int ok = results.Count(r => r.Ok), bad = results.Count(r => !r.Ok && !r.Cancelled);
            bool stopped = results.Any(r => r.Cancelled) || results.Count < jobs.Count;
            bgStatus = stopped ? $"Stopped: {ok} of {jobs.Count} done." : bad == 0 ? $"Done: {ok} of {jobs.Count}." : $"Finished: {ok} done, {bad} failed.";
            UpdLog("background job end: " + bgStatus);
            // the progress notification becomes the result notification (one toast, not two)
            if (stopped) Toasts.Done(heading.TrimEnd() + " stopped", bgStatus);
            else if (bad == 0) Toasts.Done(jobs.Count == 1 ? jobs[0].Name + " is done" : "All done", jobs.Count == 1 ? "Finished without errors." : $"{ok} of {jobs.Count} finished.");
            else
            {
                var first = results.First(r => !r.Ok && !r.Cancelled);
                Toasts.Done("Update failed", $"{first.Job.Name}: {first.Message}" + (bad > 1 ? $" (+{bad - 1} more)" : ""));
            }
        }
        return results;
    }
}
