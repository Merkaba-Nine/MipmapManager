using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using Spectre.Console;

namespace MipmapManager.Server;

/// <summary>
/// Prints Mipmap Manager's startup block in the SPT server window: a loading bar in the same style
/// as SPT's bundle loader, then the launch line, the detected GPU and the budget mode.
/// </summary>
[Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
public sealed class StartupBanner(ISptLogger<StartupBanner> logger) : IOnLoad
{
    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        ClientSettings settings = ClientSettings.Default;
        GpuInfo? gpu = null;
        bool clientInstalled = false;

        try
        {
            await AnsiConsole.Progress()
                .AutoClear(false)
                .HideCompleted(false)
                .Columns(new SpinnerColumn(), new TaskDescriptionColumn(), new ProgressBarColumn(),
                         new PercentageColumn(), new RemainingTimeColumn())
                .StartAsync(async ctx =>
                {
                    var task = ctx.AddTask("Mipmap Manager", new ProgressTaskSettings { MaxValue = 100 });
                    var rng = new Random();

                    // Real work, spread over 1 to 2 seconds with small uneven steps.
                    task.Description = "Mipmap Manager: reading settings";
                    settings = ClientSettings.Load();
                    await Stutter(task, 30, rng, cancellationToken);

                    task.Description = "Mipmap Manager: detecting GPU";
                    gpu = GpuInfo.Detect();
                    await Stutter(task, 70, rng, cancellationToken);

                    task.Description = "Mipmap Manager: checking client plugin";
                    clientInstalled = ClientSettings.ClientPluginInstalled();
                    await Stutter(task, 100, rng, cancellationToken);

                    task.Description = "Mipmap Manager";
                    task.Value = 100;
                });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never block the server over a cosmetic banner.
            logger.Warning("Mipmap Manager: progress display unavailable (" + ex.Message + ")");
        }

        logger.Success("Mipmap Manager launched successfully");
        logger.Info(gpu != null
            ? $"Mipmap Manager: GPU detected: {gpu.Name} ({gpu.VramMb / 1024f:F1} GB)"
            : "Mipmap Manager: GPU not detected, the game client will detect it");
        logger.Info("Mipmap Manager: " + settings.Describe());
        if (!clientInstalled)
            logger.Warning("Mipmap Manager: client plugin not found in BepInEx\\plugins, the budget and overlay won't run in game");
    }

    private static async Task Stutter(ProgressTask task, double target, Random rng, CancellationToken ct)
    {
        while (task.Value < target)
        {
            await Task.Delay(rng.Next(35, 140), ct);
            double step = rng.NextDouble() < 0.2 ? rng.Next(8, 15) : rng.Next(2, 6);
            task.Value = Math.Min(target, task.Value + step);
        }
    }
}
