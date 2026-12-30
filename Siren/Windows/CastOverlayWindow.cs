using System.Numerics;
using Siren.Core.Config;
using Siren.Core.Models;
using Siren.Core.Security;
using Siren.Core.Tracking;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Siren.Windows;

public sealed class CastOverlayWindow : Window, IDisposable
{
    private static readonly ActiveCastState[] DummyCasts =
    [
        new(1, "Preview Boss", 1001, "Interruptible Flare", 101, DamageType.Magic, true, 2.2f, 4.0f, "Main Tank", WatchSourceFlags.Boss),
        new(2, "Preview Add", 1002, "Heavy Cleave", 102, DamageType.Physical, false, 1.4f, 3.0f, "Main Tank", WatchSourceFlags.Target),
    ];

    private readonly SirenSettings settings;
    private readonly CastTracker tracker;
    private readonly ITextureProvider textureProvider;

    public CastOverlayWindow(
        SirenSettings settings,
        CastTracker tracker,
        ITextureProvider textureProvider)
        : base(
            "Siren Overlay###SirenOverlay",
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.settings = settings;
        this.tracker = tracker;
        this.textureProvider = textureProvider;

        RespectCloseHotkey = false;
        IsOpen = true;
    }

    public void Dispose()
    {
    }

    public override bool DrawConditions()
    {
        if (!settings.OverlayEnabled)
        {
            return false;
        }

        return settings.OverlayPreviewDummy || tracker.ActiveCasts.Count > 0;
    }

    public override void PreDraw()
    {
        if (settings.OverlayLocked)
        {
            Flags |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoResize;
        }
        else
        {
            Flags &= ~(ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoResize);
        }

        BgAlpha = Math.Clamp(settings.OverlayOpacity, 0.1f, 1.0f);
    }

    public override void Draw()
    {
        var scale = Math.Clamp(settings.OverlayScale, 0.6f, 2.0f) * ImGuiHelpers.GlobalScale;
        var barWidth = 300f * scale;
        var barHeight = 24f * scale;
        var maxBars = Math.Clamp(settings.OverlayMaxBars, 1, 12);

        IReadOnlyList<ActiveCastState> casts = tracker.ActiveCasts.Count > 0
            ? tracker.ActiveCasts
            : settings.OverlayPreviewDummy
                ? DummyCasts
                : [];

        var count = Math.Min(casts.Count, maxBars);
        for (var i = 0; i < count; i++)
        {
            var cast = casts[i];
            if (i > 0)
            {
                ImGui.Spacing();
            }

            DrawCastBar(cast, barWidth, barHeight, scale);
        }
    }

    private void DrawCastBar(ActiveCastState cast, float barWidth, float barHeight, float scale)
    {
        if (settings.OverlayShowIcon && cast.ActionIconId > 0)
        {
            var iconSize = new Vector2(barHeight, barHeight);
            var wrap = textureProvider.GetFromGameIcon(new GameIconLookup(cast.ActionIconId)).GetWrapOrDefault();
            if (wrap is not null)
            {
                ImGui.Image(wrap.Handle, iconSize);
                ImGui.SameLine(0, 6f * scale);
            }
        }

        var barColor = cast.IsInterruptible
            ? new Vector4(0.92f, 0.28f, 0.24f, 0.95f)
            : cast.DamageType switch
            {
                DamageType.Magic => new Vector4(0.24f, 0.68f, 0.96f, 0.92f),
                DamageType.Physical => new Vector4(0.95f, 0.56f, 0.20f, 0.92f),
                DamageType.Unaspected => new Vector4(0.75f, 0.42f, 0.92f, 0.92f),
                _ => new Vector4(0.55f, 0.58f, 0.64f, 0.90f),
            };

        var actionText = TextSanitizer.SanitizeText(cast.ActionName);
        var label = settings.OverlayShowRemainingTime
            ? $"{actionText} ({cast.RemainingSeconds:0.0}s)"
            : actionText;

        using (ImRaii.PushColor(ImGuiCol.PlotHistogram, barColor))
        {
            ImGui.ProgressBar(cast.Progress, new Vector2(barWidth, barHeight), label);
        }

        var caster = TextSanitizer.SanitizeText(cast.CasterName);
        if (!string.IsNullOrWhiteSpace(caster))
        {
            var meta = settings.OverlayShowDamageType
                ? $"{caster} [{cast.DamageType}{(cast.IsInterruptible ? " · Interrupt" : string.Empty)}]"
                : caster;
            ImGui.TextDisabled(meta);
        }
    }
}
