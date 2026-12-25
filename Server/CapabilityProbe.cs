using ZZZManager.Core;
using ZZZManager.Ocr;
using ZZZManager.Scanning;

namespace ZZZManager.Server;

/// <summary>
/// Evaluates the capability health exposed by <c>GET /health</c>: for each manager action it
/// reports whether the build supports it and whether it can run right now. Readiness needs the
/// layout profile used by the action, a passing OCR model preflight and the game window.
/// </summary>
public static class CapabilityProbe
{
    public const string AgentProfileName = "agent-en-1920x1080";
    public const string DismantleProfileName = "dismantle-en-1920x1080";

    private static readonly object Gate = new();
    private static OcrModelStatus? _ocrStatus;

    public static HealthCapabilities Evaluate(bool gameAlive, bool dryRun)
    {
        var ocr = OcrStatus();
        var capabilities = new HealthCapabilities
        {
            DryRun = dryRun,
            OcrReady = ocr.Ok,
        };

        ScanProfileFile? profiles = null;
        string? profileError = null;
        try
        {
            profiles = ScanProfileFile.Load();
        }
        catch (Exception ex)
        {
            profileError = $"scan profiles could not be loaded ({ex.Message})";
        }

        var agent = profiles?.Find(AgentProfileName);
        var warehouse = profiles?.Find(ScanOptions.DefaultProfileName);
        var dismantle = profiles?.Find(DismantleProfileName);

        capabilities.Lock = EvaluateAction(
            ocr,
            gameAlive,
            profileError,
            agent is not null && warehouse is not null,
            $"layout profile {AgentProfileName} or {ScanOptions.DefaultProfileName} is missing");
        capabilities.Dismantle = EvaluateAction(
            ocr,
            gameAlive,
            profileError,
            agent is not null && warehouse is not null,
            $"layout profile {AgentProfileName} or {ScanOptions.DefaultProfileName} is missing");
        capabilities.Equip = EvaluateAction(
            ocr,
            gameAlive,
            profileError,
            agent is not null,
            $"layout profile {AgentProfileName} is missing");
        capabilities.Tune = EvaluateAction(
            ocr,
            gameAlive,
            profileError,
            HasTuneLayout(agent),
            $"tune layout is missing from profile {AgentProfileName}");
        capabilities.Upgrade = EvaluateAction(
            ocr,
            gameAlive,
            profileError,
            HasUpgradeLayout(agent),
            $"upgrade layout is missing from profile {AgentProfileName}");
        capabilities.DismantleDiscarded = EvaluateAction(
            ocr,
            gameAlive,
            profileError,
            dismantle?.Dismantle is not null
                && dismantle.Dismantle.TitleRect.Length >= 4
                && dismantle.Dismantle.QuickSelectButtonRect.Length >= 4
                && dismantle.Dismantle.DismantleButtonRect.Length >= 4,
            $"dismantle layout is missing from profile {DismantleProfileName}");
        return capabilities;
    }

    private static ActionCapabilityHealth EvaluateAction(
        OcrModelStatus ocr,
        bool gameAlive,
        string? profileError,
        bool layoutReady,
        string layoutReason)
    {
        string? reason = null;
        if (profileError is not null)
        {
            reason = profileError;
        }
        else if (!layoutReady)
        {
            reason = layoutReason;
        }
        else if (!ocr.Ok)
        {
            reason = $"OCR model is not ready: {ocr.Summary}";
        }
        else if (!gameAlive)
        {
            reason = "game window not found (open the game)";
        }

        return new ActionCapabilityHealth
        {
            Supported = true,
            Ready = reason is null,
            Reason = reason,
        };
    }

    private static bool HasTuneLayout(ScanProfile? profile)
    {
        var tune = profile?.Tune;
        return tune is not null
            && tune.TuneButton01.Length >= 4
            && tune.TuneButton10.Length >= 4
            && tune.TrackSettingsButton.Length >= 4
            && tune.SlotPoints.Count >= 6;
    }

    private static bool HasUpgradeLayout(ScanProfile? profile)
    {
        var upgrade = profile?.Upgrade;
        return upgrade is not null
            && upgrade.EnhanceButtonRect.Length >= 4
            && upgrade.MenuTitleRect.Length >= 4
            && upgrade.LevelRect.Length >= 4
            && upgrade.StatusRect.Length >= 4
            && upgrade.AddButtonRect.Length >= 4
            && upgrade.UpgradeButtonRect.Length >= 4;
    }

    private static OcrModelStatus OcrStatus()
    {
        lock (Gate)
        {
            // The model file does not change while the manager runs; hash it once per process so
            // /health stays fast.
            return _ocrStatus ??= OcrModelPreflight.Check(loadSession: false);
        }
    }
}
