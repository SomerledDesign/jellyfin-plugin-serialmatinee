using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.SerialMatinee;

/// <summary>Dashboard → Scheduled Tasks → "SerialMatinee: rescan serials".</summary>
public class RescanTask : IScheduledTask
{
    private readonly MatineeService _matinee;

    public RescanTask(MatineeService matinee)
    {
        _matinee = matinee;
    }

    public string Name => "SerialMatinee: rescan serials";

    public string Key => "SerialMatineeRescan";

    public string Description => "Re-reads the Serials folder and the matinee slot folders.";

    public string Category => "SerialMatinee";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        _matinee.Rescan("scheduled task");
        progress.Report(100);
        return Task.CompletedTask;
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(12).Ticks };
    }
}
