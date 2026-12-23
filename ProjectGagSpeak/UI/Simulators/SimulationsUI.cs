using CkCommons.Gui;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using GagSpeak.Services.Mediator;
using GagSpeak.Utils;
using GagspeakAPI.HardcoreEscape;

namespace GagSpeak.Gui;

#region I hate all of this
// AI has the memory of a goldfish. This was basically from the demo structs.
public readonly record struct StruggleLogEntry(
    int AttemptNumber,
    int HitNumber,
    bool IsHit,
    float StruggleRoll,
    float StruggleChance,
    float StartT,
    float StartD,
    float EndT,
    float EndD,
    float DeltaT,
    float DeltaD,
    float? SlipRoll,
    float SlipChance,
    EscapeOutcome Outcome);

// I hate this container, it should be reworked as helper functions within this GUI itself.
// Repurpose it so it does not depend on preset data, the preset should be an IActiveBinding item used for Simulator purposes.
public sealed class EscapeArenaSession
{
    public string ActivePresetId = "heavy-tape";

    public byte InitialTightness = 85;
    public byte InitialIntegrity = 90;
    public byte Rigidity = 85;
    public byte Fragility = 80;
    public byte Complexity = 45;
    public float StrugglePower = 8.0f;
    // Current recorded values of the state.
    public float LiveTightness = 85f;
    public float LiveIntegrity = 90f;
    public int AttemptCount;
    public int HitCount;
    public EscapeOutcome EscapeStatus = EscapeOutcome.None;
    public string EscapeTitle = string.Empty;
    public string EscapeReason = string.Empty;

    public StruggleRollResult? LastRoll;
    public int LastRollAttemptNum;
    public int LastRollHitNum;

    public readonly List<StruggleLogEntry> StruggleLog = new(100);
    public AutoStruggleSimResult? BenchmarkStats;

    // UI View State
    public int BottomTab; // 0 = Progression Table, 1 = Live RNG Roll Log
    public int HoveredHitIndex = -1;

    public bool IsEscaped => EscapeStatus is EscapeOutcome.EscapedBreak or EscapeOutcome.EscapedSlack or EscapeOutcome.EscapedSlip;

    public void LoadPreset(in EscapePreset preset)
    {
        ActivePresetId = preset.Id;
        InitialTightness = preset.Tightness;
        InitialIntegrity = preset.Integrity;
        Rigidity = preset.Rigidity;
        Fragility = preset.Fragility;
        Complexity = preset.Complexity;
        StrugglePower = preset.BasePower;
        BenchmarkStats = null;
        ResetArena();
    }

    public void ResetArena()
    {
        LiveTightness = InitialTightness;
        LiveIntegrity = InitialIntegrity;
        AttemptCount = 0;
        HitCount = 0;
        EscapeStatus = EscapeOutcome.None;
        EscapeTitle = string.Empty;
        EscapeReason = string.Empty;
        LastRoll = null;
        StruggleLog.Clear();
    }

    public void ExecuteAttempt()
    {
        if (IsEscaped)
            return;

        var rng = Random.Shared;
        var res = EscapeUtils.AttemptStruggle(LiveTightness, LiveIntegrity, Rigidity, Fragility, Complexity, StrugglePower, rng);

        AttemptCount++;
        if (res.IsHit)
            HitCount++;

        LiveTightness = res.EndTightness;
        LiveIntegrity = res.EndIntegrity;
        LastRoll = res;
        LastRollAttemptNum = AttemptCount;
        LastRollHitNum = HitCount;

        if (res.IsEscaped)
        {
            EscapeStatus = res.Outcome;
            switch (res.Outcome)
            {
                case EscapeOutcome.EscapedBreak:
                    EscapeTitle = "STRUCTURAL BREAK ESCAPE!";
                    EscapeReason = $"Integrity dropped to 0.0 on Hit #{HitCount} (Attempt #{AttemptCount}). The restraint tore completely apart!";
                    break;
                case EscapeOutcome.EscapedSlack:
                    EscapeTitle = "COMPLETE SLACK ESCAPE!";
                    EscapeReason = $"Tightness dropped to 0.0 on Hit #{HitCount} (Attempt #{AttemptCount}). The wraps came completely undone!";
                    break;
                case EscapeOutcome.EscapedSlip:
                    EscapeTitle = "EARLY SLIP-OUT ESCAPE!";
                    EscapeReason = $"Slipped free at Tightness T = {res.EndTightness:F1} (Slip Threshold {res.StepMetrics.SlipThreshold:F1}) with {res.EndIntegrity:F1}% Integrity still intact! (Rolled {(res.SlipRoll ?? 0f) * 100f:F1}% vs {res.SlipChanceChecked * 100f:F1}% chance)";
                    break;
            }
        }

        if (StruggleLog.Count >= 100)
            StruggleLog.RemoveAt(StruggleLog.Count - 1);

        StruggleLog.Insert(0, new StruggleLogEntry(
            AttemptNumber: AttemptCount,
            HitNumber: HitCount,
            IsHit: res.IsHit,
            StruggleRoll: res.StruggleRoll,
            StruggleChance: res.StruggleChance,
            StartT: res.StartTightness,
            StartD: res.StartIntegrity,
            EndT: res.EndTightness,
            EndD: res.EndIntegrity,
            DeltaT: res.DeltaTightness,
            DeltaD: res.DeltaIntegrity,
            SlipRoll: res.SlipRoll,
            SlipChance: res.SlipChanceChecked,
            Outcome: res.Outcome));
    }

    public void RunAutoEscape(int runs = 1000)
    {
        BenchmarkStats = EscapeUtils.RunAutoStruggleSimulation(
            InitialTightness, InitialIntegrity, Rigidity, Fragility, Complexity, StrugglePower, runs);
    }
}
#endregion

// Run simulations of various underlying systems GagSpeak utilizes for testing and development purposes.
public class SimulationsUI : WindowMediatorSubscriberBase
{
    // The following is only to satisfy the initial vibe-coded mockup. Move to CkColors and ImGuiColors later.
    private static readonly uint ColBgDeep = ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.06f, 0.11f, 1.00f));
    private static readonly uint ColCardBg = ImGui.ColorConvertFloat4ToU32(new Vector4(0.06f, 0.09f, 0.16f, 0.95f));
    private static readonly uint ColCardSelected = ImGui.ColorConvertFloat4ToU32(new Vector4(0.11f, 0.16f, 0.26f, 1.00f));
    private static readonly uint ColBorder = ImGui.ColorConvertFloat4ToU32(new Vector4(0.18f, 0.23f, 0.32f, 1.00f));
    private static readonly uint ColAmber = ImGui.ColorConvertFloat4ToU32(new Vector4(0.98f, 0.75f, 0.14f, 1.00f));
    private static readonly uint ColRose = ImGui.ColorConvertFloat4ToU32(new Vector4(0.96f, 0.25f, 0.37f, 1.00f));
    private static readonly uint ColCyan = ImGui.ColorConvertFloat4ToU32(new Vector4(0.13f, 0.83f, 0.93f, 1.00f));
    private static readonly uint ColOrange = ImGui.ColorConvertFloat4ToU32(new Vector4(0.98f, 0.57f, 0.24f, 1.00f));
    private static readonly uint ColEmerald = ImGui.ColorConvertFloat4ToU32(new Vector4(0.06f, 0.73f, 0.51f, 1.00f));
    private static readonly uint ColEmeraldFill = ImGui.ColorConvertFloat4ToU32(new Vector4(0.06f, 0.73f, 0.51f, 0.18f));
    private static readonly uint ColPurple = ImGui.ColorConvertFloat4ToU32(new Vector4(0.66f, 0.33f, 0.97f, 1.00f));
    private static readonly uint ColSlateMuted = ImGui.ColorConvertFloat4ToU32(new Vector4(0.58f, 0.64f, 0.72f, 0.55f));

    // ImGui Vector4 Text & Theme Colors
    private static readonly Vector4 VecWhite = new(0.96f, 0.98f, 1.00f, 1f);
    private static readonly Vector4 VecAmber = new(0.98f, 0.75f, 0.14f, 1f);
    private static readonly Vector4 VecRose = new(0.96f, 0.38f, 0.48f, 1f);
    private static readonly Vector4 VecCyan = new(0.22f, 0.83f, 0.95f, 1f);
    private static readonly Vector4 VecOrange = new(0.98f, 0.60f, 0.28f, 1f);
    private static readonly Vector4 VecEmerald = new(0.20f, 0.85f, 0.62f, 1f);
    private static readonly Vector4 VecPurple = new(0.76f, 0.52f, 0.99f, 1f);
    private static readonly Vector4 VecIndigo = new(0.55f, 0.60f, 0.98f, 1f);
    private static readonly Vector4 VecMuted = new(0.58f, 0.64f, 0.72f, 1f);

    // Again, heavily fix this later please.
    private EscapeArenaSession _session = new();

    public SimulationsUI(ILogger<SimulationsUI> logger, GagspeakMediator mediator)
        : base(logger, mediator, "Simulations UI")
    {
        this.SetBoundaries(new(630, 475), ImGui.GetIO().DisplaySize);
    }

    protected override void DrawInternal()
    {
        try
        {
            var liveStep = EscapeUtils.CalculateStruggleStep(_session.LiveTightness, _session.LiveIntegrity,
                _session.Rigidity, _session.Fragility, _session.Complexity, _session.StrugglePower);

            var initialStep = EscapeUtils.CalculateStruggleStep(_session.InitialTightness, _session.InitialIntegrity,
                _session.Rigidity, _session.Fragility, _session.Complexity, _session.StrugglePower);

            var progression = EscapeUtils.GetDeterministicProgression(_session.InitialTightness, _session.InitialIntegrity,
                _session.Rigidity, _session.Fragility, _session.Complexity, _session.StrugglePower);

            // Top header bar for loading in presets and resetting the arena.
            DrawTopHeaderBar();
            ImGui.Spacing();
            DrawPresetRibbon();
            ImGui.Spacing();

            // Main 2-Column Workbench (Left: 5 Variable Sliders | Right: Live Struggle Arena)
            const ImGuiTableFlags workbenchFlags = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV;
            using (var wbTable = ImRaii.Table("##MainWorkbenchGrid", 2, workbenchFlags))
            {
                if (wbTable)
                {
                    ImGui.TableSetupColumn("LeftControls", ImGuiTableColumnFlags.WidthStretch, 0.42f);
                    ImGui.TableSetupColumn("RightArena", ImGuiTableColumnFlags.WidthStretch, 0.58f);
                    ImGui.TableNextRow();

                    ImGui.TableNextColumn();
                    DrawLeftVariableSlidersPanel(in liveStep);

                    ImGui.TableNextColumn();
                    DrawRightLiveArenaPanel(in liveStep);
                }
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // The 4-Step Struggle Calculation (Live Equation Inspector)
            DrawFourStepEquationInspector(in liveStep);

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Deterministic Hit-by-Hit Progression Chart, Legend, Table & Live Log
            DrawBottomProgressionSection(in initialStep, progression);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error drawing Simulations UI");
        }
    }

    private void DrawTopHeaderBar()
    {
        using var _ = ImRaii.Group();
        ImGui.TextColored(VecCyan, "5-VARIABLE PROBABILISTIC RESTRAINT & STRUGGLE SIMULATOR");
        ImGui.SameLine();
        ImGui.TextColored(VecMuted, "[5-Byte State Model]");

        float rightButtonsWidth = 285f;
        float avail = ImGui.GetContentRegionAvail().X;
        if (avail > rightButtonsWidth + 20f)
            ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - rightButtonsWidth);

        if (ImGui.Button("Run Auto-Escape"))
            _session.RunAutoEscape(1000);

        ImGui.SameLine();
        if (ImGui.Button("Reset Arena"))
            _session.ResetArena();
    }

    private void DrawPresetRibbon()
    {
        ImGui.TextColored(VecMuted, "QUICK-LOAD ITEM & KNOT PRESETS");
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 310f);
        ImGui.TextDisabled("Select a restraint profile or customize sliders below");

        using var t = ImRaii.Table("##PresetsRibbon", EscapeUtils.Presets.Length, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.BordersOuter);
        if (!t) return;

        ImGui.TableNextRow();
        for (var i = 0; i < EscapeUtils.Presets.Length; i++)
        {
            ref readonly var preset = ref EscapeUtils.Presets[i];
            ImGui.TableNextColumn();

            var isSelected = _session.ActivePresetId == preset.Id;
            ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, isSelected ? ColCardSelected : ColCardBg);

            using var id = ImRaii.PushId(preset.Id);
            using var _ = ImRaii.Group();

            var badgeCol = i switch
            {
                0 => VecAmber,
                1 => VecCyan,
                2 => VecPurple,
                3 => VecEmerald,
                _ => VecRose
            };

            ImGui.TextColored(badgeCol, $"[{preset.Badge.ToUpperInvariant()}]");
            if (isSelected)
            {
                ImGui.SameLine();
                ImGui.TextColored(VecCyan, "●");
            }

            ImGui.TextColored(VecWhite, preset.Name);
            ImGui.TextDisabled(preset.Subtitle);

            // Mini 5-stat readout row
            ImGui.Spacing();
            ImGui.TextColored(VecAmber, $"T0:{preset.Tightness}");
            ImGui.SameLine(0, 6);
            ImGui.TextColored(VecRose, $"D0:{preset.Integrity}");
            ImGui.SameLine(0, 6);
            ImGui.TextColored(VecCyan, $"R:{preset.Rigidity}");
            ImGui.SameLine(0, 6);
            ImGui.TextColored(VecOrange, $"F:{preset.Fragility}");
            ImGui.SameLine(0, 6);
            ImGui.TextColored(VecPurple, $"C:{preset.Complexity}");

            if (ImGui.Button(isSelected ? "Loaded##btn" : "Select Preset##btn", new Vector2(-1f, 0f)))
                _session.LoadPreset(in preset);

            if (ImGui.IsItemHovered())
            {
                using var tt = ImRaii.Tooltip();
                ImGui.PushTextWrapPos(320f);
                ImGui.TextUnformatted(preset.Description);
                ImGui.PopTextWrapPos();
            }
        }
    }

    public void DrawLeftVariableSlidersPanel(in StruggleStepMetrics liveStep)
    {
        using var group = ImRaii.Group();

        ImGui.TextColored(VecWhite, "1. THE 5 RESTRAINT VARIABLES");
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 155f);
        ImGui.TextDisabled("Range: 0-100 (1 byte each)");
        ImGui.Separator();

        // Group A: 2 Dynamic State Values
        ImGui.TextColored(VecAmber, "DYNAMIC STATE VALUES (2 BYTES ACTIVE)");
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 135f);
        ImGui.TextDisabled("Deplete during struggles");

        // Tightness (T) Slider
        int tVal = (int)MathF.Round(_session.LiveTightness);
        if (DrawByteSliderCard(
            symbol: "T",
            name: "Tightness",
            role: "Snugness / Slack",
            value: ref tVal,
            initialValue: _session.InitialTightness,
            accentColor: VecAmber,
            description: $"Restricts Leverage ({liveStep.Leverage:F2}) and gates Slip-Out until T < {liveStep.SlipThreshold:F1}."))
        {
            _session.ActivePresetId = "custom";
            _session.InitialTightness = (byte)tVal;
            _session.LiveTightness = tVal;
            _session.EscapeStatus = EscapeOutcome.None;
        }

        // Durability / Integrity (D) Slider
        int dVal = (int)MathF.Round(_session.LiveIntegrity);
        if (DrawByteSliderCard(
            symbol: "D",
            name: "Durability (Integrity)",
            role: "Structural Integrity",
            value: ref dVal,
            initialValue: _session.InitialIntegrity,
            accentColor: VecRose,
            description: $"Holds Rigidity in place (Grip G = {liveStep.StructuralGrip:F2}). Breaks immediately if D hits 0."))
        {
            _session.ActivePresetId = "custom";
            _session.InitialIntegrity = (byte)dVal;
            _session.LiveIntegrity = dVal;
            _session.EscapeStatus = EscapeOutcome.None;
        }

        ImGui.Spacing();
        ImGui.Separator();

        // Group B: 3 Static Item-Trait Coefficients
        ImGui.TextColored(VecCyan, "ITEM-TRAIT COEFFICIENTS (3 BYTES STATIC)");
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 135f);
        ImGui.TextDisabled("Define physical behavior");

        // Rigidity (R) Slider
        int rVal = _session.Rigidity;
        if (DrawByteSliderCard(
            symbol: "R",
            name: "Rigidity",
            role: "Stretch Resistance",
            value: ref rVal,
            initialValue: null,
            accentColor: VecCyan,
            description: "How strongly intact Durability resists stretching AND how much tension releases per tear."))
        {
            _session.ActivePresetId = "custom";
            _session.Rigidity = (byte)rVal;
        }

        // Fragility (F) Slider
        int fVal = _session.Fragility;
        if (DrawByteSliderCard(
            symbol: "F",
            name: "Fragility",
            role: "Tear Vulnerability & Cascade",
            value: ref fVal,
            initialValue: null,
            accentColor: VecOrange,
            description: $"Controls base tear damage and Tear Cascade Multiplier (currently {liveStep.TearMultiplier:F2}x)."))
        {
            _session.ActivePresetId = "custom";
            _session.Fragility = (byte)fVal;
        }

        // Complexity (C) Slider
        int cVal = _session.Complexity;
        float slipScalePct = (1f - 0.4f * (_session.Complexity * 0.01f)) * 100f;
        if (DrawByteSliderCard(
            symbol: "C",
            name: "Complexity",
            role: "Knot / Geometry Intricacy",
            value: ref cVal,
            initialValue: null,
            accentColor: VecPurple,
            description: $"Sets Slip Threshold T_slip = {liveStep.SlipThreshold:F1} and scales slip probability by {slipScalePct:F0}%."))
        {
            _session.ActivePresetId = "custom";
            _session.Complexity = (byte)cVal;
        }

        ImGui.Spacing();
        ImGui.Separator();

        // Base Struggle Power (P)
        DrawFloatSliderCard(
            symbol: "P",
            name: "Base Struggle Power",
            role: "Player Impulse Per Input",
            value: ref _session.StrugglePower,
            min: 1.0f,
            max: 20.0f,
            accentColor: VecEmerald,
            description: "Base force applied on each successful struggle roll (Default P = 8.0).");
    }

    private static bool DrawByteSliderCard(string symbol, string name, string role, ref int value, byte? initialValue, Vector4 accentColor, string description)
    {
        using var id = ImRaii.PushId(symbol);
        using var t = ImRaii.Table("##SliderCard", 1, ImGuiTableFlags.BordersOuter);
        if (!t) return false;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);

        // Header line: [Symbol] Name - Role ...... Value (Init: X)
        ImGui.TextColored(accentColor, $"[{symbol}]");
        ImGui.SameLine();
        ImGui.TextColored(VecWhite, name);
        ImGui.SameLine();
        ImGui.TextDisabled($"— {role}");

        var valText = initialValue.HasValue && initialValue.Value != value ? $"{value} (Init: {initialValue.Value})" : $"{value}";
        var textW = ImGui.CalcTextSize(valText).X;
        ImGui.SameLine(Math.Max(200f, ImGui.GetContentRegionAvail().X - textW));
        ImGui.TextColored(accentColor, valText);

        // Interactive Slider
        ImGui.SetNextItemWidth(-1f);
        using (ImRaii.PushColor(ImGuiCol.SliderGrab, accentColor).Push(ImGuiCol.SliderGrabActive, accentColor))
        {
            var changed = ImGui.SliderInt("##slider", ref value, 0, 100);
            ImGui.TextWrapped(description);
            return changed;
        }
    }

    private static bool DrawFloatSliderCard(string symbol, string name, string role, ref float value, float min, float max, Vector4 accentColor, string description)
    {
        using var id = ImRaii.PushId(symbol);
        using var t = ImRaii.Table("##FloatSliderCard", 1, ImGuiTableFlags.BordersOuter);
        if (!t) return false;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);

        ImGui.TextColored(accentColor, $"[{symbol}]");
        ImGui.SameLine();
        ImGui.TextColored(VecWhite, name);
        ImGui.SameLine();
        ImGui.TextDisabled($"— {role}");

        var valText = $"{value:F1}";
        var textW = ImGui.CalcTextSize(valText).X;
        ImGui.SameLine(Math.Max(200f, ImGui.GetContentRegionAvail().X - textW));
        ImGui.TextColored(accentColor, valText);

        ImGui.SetNextItemWidth(-1f);
        using (ImRaii.PushColor(ImGuiCol.SliderGrab, accentColor).Push(ImGuiCol.SliderGrabActive, accentColor))
        {
            var changed = ImGui.SliderFloat("##fslider", ref value, min, max, "%.1f");
            ImGui.TextWrapped(description);
            return changed;
        }
    }

    public void DrawRightLiveArenaPanel(in StruggleStepMetrics liveStep)
    {
        using var _ = ImRaii.Group();

        // Top Arena Header + Attempt/Hit Counters
        ImGui.TextColored(VecEmerald, "2. INTERACTIVE LIVE STRUGGLE ARENA");
        string counters = $"Attempts: {_session.AttemptCount}   |   Successful Hits: {_session.HitCount}";
        float cw = ImGui.CalcTextSize(counters).X;
        ImGui.SameLine(Math.Max(240f, ImGui.GetContentRegionAvail().X - cw));
        ImGui.TextColored(VecCyan, counters);
        ImGui.Separator();

        // Inner 2-Column Grid: Left = Radial Visualizer + Status | Right = Gauges + 6 Metric Tiles
        using (var grid = ImRaii.Table("##ArenaInnerGrid", 2, ImGuiTableFlags.SizingStretchProp))
        {
            if (grid)
            {
                ImGui.TableSetupColumn("RadialCol", ImGuiTableColumnFlags.WidthFixed, 225f);
                ImGui.TableSetupColumn("GaugesAndTilesCol", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextRow();

                // Left Column: Radial Ring + Legend + Status Box
                ImGui.TableNextColumn();
                DrawRadialVisualizerCard(in liveStep, _session.IsEscaped, _session.EscapeStatus);

                // Right Column: Tightness Gauge, Durability Gauge, and 3x2 Metric Tiles Grid
                ImGui.TableNextColumn();
                DrawTightnessGaugeCard(in liveStep);
                ImGui.Spacing();
                DrawIntegrityGaugeCard(in liveStep);
                ImGui.Spacing();
                DrawSixMetricTilesGrid(in liveStep);
            }
        }

        ImGui.Spacing();

        // Escape Celebration Banner OR Last Roll Telemetry Strip
        if (_session.IsEscaped)
        {
            DrawEscapeCelebrationBanner();
        }
        else if (_session.LastRoll.HasValue)
        {
            DrawLastRollTelemetryStrip(_session.LastRoll.Value);
        }

        ImGui.Spacing();

        // 3 Interactive Action Buttons Bar
        DrawArenaActionButtonsBar();

        // Benchmark Panel (if triggered)
        if (_session.BenchmarkStats.HasValue)
        {
            ImGui.Spacing();
            DrawBenchmarkPanel(_session.BenchmarkStats.Value);
        }
    }

    private static void DrawRadialVisualizerCard(in StruggleStepMetrics step, bool isEscaped, EscapeOutcome outcome, float diameter = 195f)
    {
        using var table = ImRaii.Table("##RadialCard", 1, ImGuiTableFlags.BordersOuter);
        if (!table) return;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);

        // Center the circle horizontally in the cell
        float cellWidth = ImGui.GetContentRegionAvail().X;
        float offsetX = Math.Max(0f, (cellWidth - diameter) * 0.5f);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offsetX);

        Vector2 pos = ImGui.GetCursorScreenPos();
        Vector2 size = new(diameter, diameter);
        ImGui.Dummy(size);

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        Vector2 center = pos + size * 0.5f;
        float scale = diameter / 220f;

        float limbRadius = 30f * scale;
        float minRingRadius = 36f * scale;
        float maxRingRadius = 86f * scale;
        float outerFrameRadius = 96f * scale;

        float currentRadius = minRingRadius + ((100f - Math.Clamp(step.Tightness, 0f, 100f)) * 0.01f) * (maxRingRadius - minRingRadius);
        float slipRadius = minRingRadius + ((100f - Math.Clamp(step.SlipThreshold, 0f, 100f)) * 0.01f) * (maxRingRadius - minRingRadius);
        bool inSlipZone = step.Tightness < step.SlipThreshold;

        // 1. Outer Reference Circle
        drawList.AddCircleFilled(center, outerFrameRadius, ColBgDeep, 64);
        drawList.AddCircle(center, outerFrameRadius, ColBorder, 64, 1.5f);

        // 2. Dashed Slip Threshold Ring (T_slip) + Top Label
        uint slipRingCol = inSlipZone ? ColEmerald : ColPurple;
        DrawDashedCircle(drawList, center, slipRadius, slipRingCol, 1.5f * scale, dashCount: 36, dutyCycle: 0.55f);

        string tSlipLabel = $"T_slip ({step.SlipThreshold:F0})";
        Vector2 tSlipSize = ImGui.CalcTextSize(tSlipLabel);
        drawList.AddText(new Vector2(center.X - tSlipSize.X * 0.5f, center.Y - slipRadius - tSlipSize.Y - 2f), ColPurple, tSlipLabel);

        // 3. Complexity Hitch Spokes
        if (!isEscaped)
        {
            int hitchCount = Math.Max(2, (int)MathF.Round(2f + (step.Complexity * 0.01f) * 10f));
            uint spokeCol = inSlipZone ? ColEmerald : ColSlateMuted;
            for (int i = 0; i < hitchCount; i++)
            {
                float angle = (i * MathF.Tau) / hitchCount;
                Vector2 dir = new(MathF.Cos(angle), MathF.Sin(angle));
                drawList.AddLine(center + dir * limbRadius, center + dir * currentRadius, spokeCol, 1.2f * scale);
            }
        }

        // 4. Active Restraint Ring (Frayed as Integrity depletes)
        if (!isEscaped)
        {
            float ringThickness = Math.Max(2f, (4f + (step.Integrity * 0.01f) * 8f) * scale);
            uint ringColor = inSlipZone ? ColEmerald : (step.Rigidity >= 75 ? ColAmber : ColCyan);

            if (step.Integrity >= 97f)
            {
                drawList.AddCircle(center, currentRadius, ringColor, 64, ringThickness);
            }
            else
            {
                int segments = 16;
                float duty = Math.Clamp(step.Integrity * 0.01f, 0.15f, 0.92f);
                DrawDashedCircle(drawList, center, currentRadius, ringColor, ringThickness, segments, duty);
            }
        }

        // 5. Inner Bound Limb Core
        uint coreFill = isEscaped ? ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.37f, 0.27f, 1f)) : ColBgDeep;
        uint coreStroke = isEscaped ? ColEmerald : ColBorder;
        drawList.AddCircleFilled(center, limbRadius, coreFill, 48);
        drawList.AddCircle(center, limbRadius, coreStroke, 48, 2.2f * scale);

        // 6. Center Readout Text
        string topText = isEscaped ? "FREE!" : $"T:{step.Tightness:F0}";
        Vector2 topSize = ImGui.CalcTextSize(topText);
        drawList.AddText(center - new Vector2(topSize.X * 0.5f, isEscaped ? topSize.Y * 0.5f : topSize.Y), 0xFFFFFFFF, topText);

        if (!isEscaped)
        {
            string botText = $"D:{step.Integrity:F0}%";
            Vector2 botSize = ImGui.CalcTextSize(botText);
            drawList.AddText(new Vector2(center.X - botSize.X * 0.5f, center.Y + 1f), ColRose, botText);
        }

        // 7. Legend under Circle
        ImGui.TextColored(VecAmber, "● Restraint Ring");
        ImGui.SameLine();
        ImGui.TextColored(VecPurple, "-- T_slip Boundary");

        // 8. Status Pill Box
        ImGui.Separator();
        if (isEscaped)
        {
            ImGui.TextColored(VecEmerald, $"UNLOCKED / ESCAPED ({outcome})");
        }
        else if (inSlipZone)
        {
            ImGui.TextColored(VecEmerald, $"In Slip-Out Zone (T < {step.SlipThreshold:F1})");
        }
        else
        {
            ImGui.TextWrapped($"Bound Tight (Need ΔT = -{(step.Tightness - step.SlipThreshold):F1} for Slip Zone)");
        }
    }

    private static void DrawTightnessGaugeCard(in StruggleStepMetrics step, float height = 18f)
    {
        using var table = ImRaii.Table("##TightnessCard", 1, ImGuiTableFlags.BordersOuter);
        if (!table)
            return;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);

        ImGui.TextColored(VecAmber, "Tightness (T) — Snugness / Slack");
        string rightLabel = $"{step.Tightness:F1} / 100";
        ImGui.SameLine(Math.Max(180f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(rightLabel).X));
        ImGui.TextColored(VecWhite, rightLabel);

        Vector2 pos = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        ImGui.Dummy(new Vector2(width, height));

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        Vector2 max = pos + new Vector2(width, height);

        drawList.AddRectFilled(pos, max, ColBgDeep, 4f);

        float tWidth = width * (Math.Clamp(step.Tightness, 0f, 100f) * 0.01f);
        if (tWidth > 1f)
            drawList.AddRectFilled(pos, new Vector2(pos.X + tWidth, max.Y), ColAmber, 4f);

        float slipX = pos.X + width * (Math.Clamp(step.SlipThreshold, 0f, 100f) * 0.01f);
        drawList.AddRectFilled(pos, new Vector2(slipX, max.Y), ColEmeraldFill, 4f);
        drawList.AddLine(new Vector2(slipX, pos.Y), new Vector2(slipX, max.Y), ColEmerald, 2f);
        drawList.AddRect(pos, max, ColBorder, 4f);

        ImGui.TextColored(VecEmerald, $"<- Slip Zone (0 to {step.SlipThreshold:F1})");
        string nextHit = $"Next Hit ΔT: -{step.DeltaTightnessTotal:F2}";
        ImGui.SameLine(Math.Max(180f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(nextHit).X));
        ImGui.TextColored(VecAmber, nextHit);
    }

    public static void DrawIntegrityGaugeCard(in StruggleStepMetrics step, float height = 16f)
    {
        using var table = ImRaii.Table("##IntegrityCard", 1, ImGuiTableFlags.BordersOuter);
        if (!table)
            return;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);

        ImGui.TextColored(VecRose, "Durability (D) — Structural Integrity");
        string rightLabel = $"{step.Integrity:F1} / 100";
        ImGui.SameLine(Math.Max(180f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(rightLabel).X));
        ImGui.TextColored(VecWhite, rightLabel);

        Vector2 pos = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        ImGui.Dummy(new Vector2(width, height));

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        Vector2 max = pos + new Vector2(width, height);

        drawList.AddRectFilled(pos, max, ColBgDeep, 4f);

        float dWidth = width * (Math.Clamp(step.Integrity, 0f, 100f) * 0.01f);
        if (dWidth > 1f)
            drawList.AddRectFilled(pos, new Vector2(pos.X + dWidth, max.Y), ColRose, 4f);

        drawList.AddRect(pos, max, ColBorder, 4f);

        ImGui.TextColored(VecOrange, $"Tear Cascade Mult: {step.TearMultiplier:F2}x");
        string nextHit = $"Next Hit ΔD: -{step.DeltaIntegrity:F2}";
        ImGui.SameLine(Math.Max(180f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(nextHit).X));
        ImGui.TextColored(VecRose, nextHit);
    }

    public static void DrawSixMetricTilesGrid(in StruggleStepMetrics step)
    {
        using var table = ImRaii.Table("##SixMetricsGrid", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchSame);
        if (!table)
            return;

        // Row 1
        ImGui.TableNextRow();
        DrawMetricTileCell(
            label: "Struggle Chance",
            symbol: "P_struggle",
            value: $"{step.StruggleChance * 100f:F1}%",
            subtext: $"~{step.ExpectedTriesPerHit:F1} tries/hit",
            valueColor: VecCyan);

        DrawMetricTileCell(
            label: "Structural Grip",
            symbol: "G = (R·D)/100²",
            value: $"{step.StructuralGrip:F3}",
            subtext: $"Blocks {step.StructuralGrip * 100f:F0}% stretch",
            valueColor: VecWhite);

        DrawMetricTileCell(
            label: "Slip-Out Chance",
            symbol: "P_slip",
            value: $"{step.CurrentSlipChance * 100f:F1}%",
            subtext: step.Tightness < step.SlipThreshold ? "Active every roll!" : $"Gated (T >= {step.SlipThreshold:F1})",
            valueColor: step.CurrentSlipChance > 0f ? VecEmerald : VecWhite);

        // Row 2
        ImGui.TableNextRow();
        DrawMetricTileCell(
            label: "Tear Multiplier",
            symbol: "M_tear",
            value: $"{step.TearMultiplier:F2}x",
            subtext: $"ΔD = -{step.DeltaIntegrity:F2}",
            valueColor: VecOrange);

        DrawMetricTileCell(
            label: "Leverage",
            symbol: "1 - 0.65(T/100)",
            value: $"{step.Leverage * 100f:F1}%",
            subtext: $"ΔT_str = -{step.DeltaTightnessStretch:F2}",
            valueColor: VecAmber);

        DrawMetricTileCell(
            label: "Slip Threshold",
            symbol: "T_slip",
            value: $"{step.SlipThreshold:F1}",
            subtext: $"From C = {step.Complexity}",
            valueColor: VecPurple);
    }

    private static void DrawMetricTileCell(
        string label,
        string symbol,
        string value,
        string subtext,
        Vector4 valueColor)
    {
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);

        ImGui.TextDisabled(label);
        ImGui.SameLine();
        ImGui.TextColored(VecMuted, $"({symbol})");

        ImGui.TextColored(valueColor, value);
        ImGui.TextDisabled(subtext);
    }

    private void DrawEscapeCelebrationBanner()
    {
        using var t = ImRaii.Table("##EscapeBanner", 1, ImGuiTableFlags.BordersOuter);
        if (!t) return;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.25f, 0.18f, 0.9f)));

        ImGui.TextColored(VecEmerald, _session.EscapeTitle);
        ImGui.TextWrapped(_session.EscapeReason);

        if (ImGui.Button("Bind Again (Reset T0, D0)"))
            _session.ResetArena();
    }

    private void DrawLastRollTelemetryStrip(in StruggleRollResult roll)
    {
        using var table = ImRaii.Table("##LastRollStrip", 1, ImGuiTableFlags.BordersOuter);
        if (!table) return;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var bg = roll.IsHit
            ? ImGui.ColorConvertFloat4ToU32(new Vector4(0.04f, 0.20f, 0.28f, 0.85f))
            : ImGui.ColorConvertFloat4ToU32(new Vector4(0.28f, 0.05f, 0.10f, 0.85f));
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, bg);

        var rollDesc = $"Rolled {roll.StruggleRoll * 100f:F1}% vs {roll.StruggleChance * 100f:F1}% P_struggle";
        var status = roll.IsHit ? $"SUCCESS (Hit #{_session.LastRollHitNum})" : "STRAINED (No Budge)";
        ImGui.TextColored(roll.IsHit ? VecCyan : VecRose, $"Attempt #{_session.LastRollAttemptNum}: {rollDesc} -> {status}");

        if (roll.IsHit)
        {
            ImGui.SameLine();
            ImGui.TextColored(VecWhite, $" |  ΔD: -{roll.DeltaIntegrity:F2}  |  ΔT: -{roll.DeltaTightness:F2}");
        }

        if (roll.SlipRoll.HasValue)
        {
            ImGui.SameLine();
            ImGui.TextColored(VecEmerald, $" |  Slip Roll: {roll.SlipRoll.Value * 100f:F1}% vs {roll.SlipChanceChecked * 100f:F1}% (Held)");
        }
    }

    public void DrawArenaActionButtonsBar()
    {
        using var table = ImRaii.Table("##ArenaActionButtons", 3, ImGuiTableFlags.SizingStretchSame);
        if (!table) return;

        ImGui.TableNextRow();

        // Button 1: STRUGGLE (Roll RNG)
        ImGui.TableNextColumn();
        using (ImRaii.Disabled(_session.IsEscaped))
        using (ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.08f, 0.55f, 0.75f, 1f)).Push(ImGuiCol.ButtonHovered, new Vector4(0.12f, 0.68f, 0.88f, 1f)))
        {
            if (ImGui.Button("STRUGGLE (Roll RNG)", new Vector2(-1f, 34f)))
                _session.ExecuteAttempt();
        }

        // Button 2: Dummy Button
        ImGui.TableNextColumn();
        using (ImRaii.Disabled(_session.IsEscaped))
        using (ImRaii.PushColor(ImGuiCol.Text, VecAmber))
        {
            if (ImGui.Button("Dummy Button", new Vector2(-1f, 34f)))
                _session.ExecuteAttempt();
        }

        // Button 3: Auto-Escape until Success (1000 attempts)
        ImGui.TableNextColumn();
        using (ImRaii.PushColor(ImGuiCol.Text, VecIndigo))
        {
            if (ImGui.Button("Run Auto-Escape", new Vector2(-1f, 34f)))
                _session.RunAutoEscape(1000);
            CkGui.AttachTooltip("Runs 1,000 simulated struggle attempts until freedom and reports average metrics.");
        }
    }

    public void DrawBenchmarkPanel(in AutoStruggleSimResult stats)
    {
        using var outer = ImRaii.Table("##auto-struggle-panel", 1, ImGuiTableFlags.BordersOuter);
        if (!outer) return;

        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.ColorConvertFloat4ToU32(new Vector4(0.08f, 0.08f, 0.22f, 0.9f)));

        ImGui.TextColored(VecIndigo, $"AUTO-ESCAPE BENCHMARK (1,000 Runs from T0={_session.InitialTightness}, D0={_session.InitialIntegrity})");
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 65f);
        if (ImGui.SmallButton("Dismiss"))
        {
            _session.BenchmarkStats = null;
            return;
        }

        if (stats.IsImpossible)
        {
            ImGui.TextColored(VecRose, "Escape is mathematically impossible with current parameters (0% damage, 0% stretch, and T0 >= T_slip).");
            return;
        }

        using var grid = ImRaii.Table("##MCStatsGrid", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchSame);
        if (!grid) return;

        ImGui.TableNextRow();
        DrawMetricTileCell("Avg Total Attempts", "Tries", $"{stats.AvgAttempts:F1}", $"Med: {stats.MedianAttempts} ({stats.MinAttempts}-{stats.P90Attempts})", VecWhite);
        DrawMetricTileCell("Avg Successful Hits", "Hits", $"{stats.AvgSuccessfulHits:F1}", "Hits to escape", VecCyan);
        DrawMetricTileCell("Escaped via Slip-Out", "Slip", $"{stats.SlipEscapePct:F1}%", "Early wriggle-free", VecEmerald);
        DrawMetricTileCell("Escaped via Break", "Break", $"{stats.BreakEscapePct:F1}%", "D=0 or T=0", VecRose);
        DrawMetricTileCell("Avg Remaining D / T", "End State", $"{stats.AvgRemainingIntegrity:F1}% D", $"At escape ({stats.AvgRemainingTightness:F1}% T)", VecAmber);
    }

    //private void DrawRadialVisualizer(in StruggleStepMetrics step, bool isEscaped, float diameter = 190f)
    //{
    //    var pos = ImGui.GetCursorScreenPos();
    //    var size = new Vector2(diameter);
    //    ImGui.Dummy(size);

    //    var drawList = ImGui.GetWindowDrawList();
    //    var center = pos + size * 0.5f;
    //    var scale = diameter / 220f;

    //    var limbRadius = 30f * scale;
    //    var minRingRadius = 36f * scale;
    //    var maxRingRadius = 86f * scale;
    //    var outerFrameRadius = 96f * scale;

    //    var currentRadius = minRingRadius + ((100f - Math.Clamp(step.Tightness, 0f, 100f)) * 0.01f) * (maxRingRadius - minRingRadius);
    //    var slipRadius = minRingRadius + ((100f - Math.Clamp(step.SlipThreshold, 0f, 100f)) * 0.01f) * (maxRingRadius - minRingRadius);
    //    var inSlipZone = step.Tightness < step.SlipThreshold;

    //    // Outer Reference Circle
    //    drawList.AddCircleFilled(center, outerFrameRadius, ColBgDeep, 64);
    //    drawList.AddCircle(center, outerFrameRadius, ColBorder, 64, 1.5f);

    //    // Dashed Slip Threshold Ring (T_slip)
    //    var slipRingCol = inSlipZone ? ColEmerald : ColPurple;
    //    DrawDashedCircle(drawList, center, slipRadius, slipRingCol, 1.5f * scale, dashCount: 36, dutyCycle: 0.55f);

    //    // Complexity Hitch Spokes connecting limb core to restraint ring
    //    if (!isEscaped)
    //    {
    //        var hitchCount = Math.Max(2, (int)MathF.Round(2f + (step.Complexity * 0.01f) * 10f));
    //        var spokeCol = inSlipZone ? ColEmerald : ColSlateMuted;
    //        for (var i = 0; i < hitchCount; i++)
    //        {
    //            var angle = (i * MathF.Tau) / hitchCount;
    //            var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
    //            drawList.AddLine(center + dir * limbRadius, center + dir * currentRadius, spokeCol, 1.2f * scale);
    //        }
    //    }

    //    // Active Restraint Ring (Segmented/Frayed as Integrity depletes)
    //    if (!isEscaped)
    //    {
    //        var ringThickness = Math.Max(2f, (4f + (step.Integrity * 0.01f) * 8f) * scale);
    //        var ringColor = inSlipZone ? ColEmerald : (step.Rigidity >= 75 ? ColAmber : ColCyan);

    //        if (step.Integrity >= 97f)
    //        {
    //            drawList.AddCircle(center, currentRadius, ringColor, 64, ringThickness);
    //        }
    //        else
    //        {
    //            // Draw frayed gaps proportional to missing integrity
    //            var segments = 16;
    //            var duty = Math.Clamp(step.Integrity * 0.01f, 0.15f, 0.92f);
    //            DrawDashedCircle(drawList, center, currentRadius, ringColor, ringThickness, segments, duty);
    //        }
    //    }

    //    // Inner Bound Limb Core
    //    var coreFill = isEscaped ? ImGui.ColorConvertFloat4ToU32(new Vector4(0.02f, 0.37f, 0.27f, 1f)) : ColBgDark;
    //    var coreStroke = isEscaped ? ColEmerald : ColBorder;
    //    drawList.AddCircleFilled(center, limbRadius, coreFill, 48);
    //    drawList.AddCircle(center, limbRadius, coreStroke, 48, 2.2f * scale);

    //    // Center Readout Text
    //    var topText = isEscaped ? "FREE!" : $"T:{step.Tightness:F0}";
    //    var topSize = ImGui.CalcTextSize(topText);
    //    drawList.AddText(center - new Vector2(topSize.X * 0.5f, isEscaped ? topSize.Y * 0.5f : topSize.Y), 0xFFFFFFFF, topText);

    //    if (!isEscaped)
    //    {
    //        var botText = $"D:{step.Integrity:F0}%";
    //        var botSize = ImGui.CalcTextSize(botText);
    //        drawList.AddText(new Vector2(center.X - botSize.X * 0.5f, center.Y + 1f), ColRose, botText);
    //    }
    //}

    private static void DrawFourStepEquationInspector(in StruggleStepMetrics step)
    {
        ImGui.TextColored(VecAmber, "3. THE 4-STEP STRUGGLE CALCULATION (LIVE EQUATION INSPECTOR)");
        var summary = $"Showing real-time math for arena state: T={step.Tightness:F1}, D={step.Integrity:F1}, R={step.Rigidity}, F={step.Fragility}, C={step.Complexity}, P={step.StrugglePower:F1}";
        ImGui.SameLine(Math.Max(360f, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(summary).X));
        ImGui.TextDisabled(summary);

        using var table = ImRaii.Table("##FourStepInspector", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchSame);
        if (!table) return;

        ImGui.TableNextRow();

        // STEP 1 CARD
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);
        ImGui.TextColored(VecCyan, "STEP 1: GRIP & STRUGGLE ROLL");
        ImGui.SameLine();
        ImGui.TextColored(VecWhite, $"[{step.StruggleChance * 100f:F1}%]");
        ImGui.TextDisabled("Measures how firmly remaining Durability locks Rigidity in place:");
        ImGui.Separator();
        ImGui.TextUnformatted($"G = ({step.Rigidity}/100) * ({step.Integrity:F1}/100) = {step.StructuralGrip:F3}");
        ImGui.TextUnformatted($"P_str = Clamp(1 - 0.55({step.Tightness * 0.01f:F2}) - 0.35({step.StructuralGrip:F2}))");
        ImGui.TextColored(VecCyan, $"P_str = {step.StruggleChance * 100f:F1}%");
        ImGui.Separator();
        ImGui.TextDisabled($"Expected attempts/hit: ~{step.ExpectedTriesPerHit:F2} tries");

        // STEP 2 CARD
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);
        ImGui.TextColored(VecOrange, "STEP 2: DURABILITY TEAR (ΔD)");
        ImGui.SameLine();
        ImGui.TextColored(VecRose, $"[-{step.DeltaIntegrity:F2} D]");
        ImGui.TextDisabled("Existing damage concentrates stress via M_tear:");
        ImGui.Separator();
        ImGui.TextUnformatted($"M_tear = 1 + 3({step.Fragility * 0.01f:F2})(1 - {step.Integrity * 0.01f:F2}) = {step.TearMultiplier:F2}x");
        ImGui.TextColored(VecRose, $"ΔD = {step.StrugglePower:F1} * {step.Fragility * 0.01f:F2} * {step.TearMultiplier:F2} = {step.DeltaIntegrity:F2}");
        ImGui.TextUnformatted($"D_new = max(0, {step.Integrity:F1} - {step.DeltaIntegrity:F2}) = {step.NextIntegrity:F1}");
        ImGui.Separator();
        ImGui.TextDisabled($"Max Cascade (at D->0): {1f + 3f * (step.Fragility * 0.01f):F2}x");

        // STEP 3 CARD
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);
        ImGui.TextColored(VecAmber, "STEP 3: TIGHTNESS LOSS (ΔT)");
        ImGui.SameLine();
        ImGui.TextColored(VecAmber, $"[-{step.DeltaTightnessTotal:F2} T]");
        ImGui.TextDisabled("Combines Direct Stretch with Tear Tension Release:");
        ImGui.Separator();
        ImGui.TextUnformatted($"Lev = 1 - 0.65({step.Tightness * 0.01f:F2}) = {step.Leverage:F2}");
        ImGui.TextColored(VecCyan, $"ΔT_stretch = {step.StrugglePower:F1} * {step.Leverage:F2} * (1 - {step.StructuralGrip:F2}) = {step.DeltaTightnessStretch:F2}");
        ImGui.TextColored(VecOrange, $"ΔT_tear = 0.50 * {step.DeltaIntegrity:F2} * ({step.Rigidity * 0.01f:F2}) = {step.DeltaTightnessTear:F2}");
        ImGui.TextColored(VecAmber, $"T_new = {step.Tightness:F1} - ({step.DeltaTightnessStretch:F2} + {step.DeltaTightnessTear:F2}) = {step.NextTightness:F1}");
        ImGui.Separator();
        ImGui.TextDisabled(step.DeltaTightnessTear > step.DeltaTightnessStretch ? "Mode: Tear Release (Rigid)" : "Mode: Direct Stretch (Plush)");

        // STEP 4 CARD
        ImGui.TableNextColumn();
        ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ColCardBg);
        ImGui.TextColored(VecEmerald, "STEP 4: ESCAPE RESOLUTION");
        ImGui.SameLine();
        ImGui.TextColored(VecEmerald, $"[{step.NextSlipChance * 100f:F1}% after hit]");
        ImGui.TextDisabled("Checks Break (D=0/T=0) or rolls P_slip when T < T_slip:");
        ImGui.Separator();
        ImGui.TextColored(VecPurple, $"T_slip = 75 - 0.55 * {step.Complexity} = {step.SlipThreshold:F2}");
        if (step.NextTightness < step.SlipThreshold)
        {
            ImGui.TextColored(VecEmerald, $"P_slip (after hit) = {step.NextSlipChance * 100f:F2}%");
        }
        else
        {
            ImGui.TextDisabled($"T_new ({step.NextTightness:F1}) >= T_slip ({step.SlipThreshold:F1}) -> 0.0% (Locked)");
        }
        ImGui.Separator();
        ImGui.TextDisabled($"Current Pre-Hit P_slip: {step.CurrentSlipChance * 100f:F2}%");
    }

    private void DrawBottomProgressionSection(in StruggleStepMetrics initialStep, IReadOnlyList<ProgressionHitRow> rows)
    {
        ImGui.TextColored(VecCyan, "4. DETERMINISTIC HIT-BY-HIT PROGRESSION & TRAJECTORY CURVE");
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 360f);

        if (ImGui.RadioButton($"Progression Table ({rows.Count} Hits)", _session.BottomTab == 0))
            _session.BottomTab = 0;
        ImGui.SameLine();
        if (ImGui.RadioButton($"Live RNG Roll Log ({_session.StruggleLog.Count})", _session.BottomTab == 1))
            _session.BottomTab = 1;

        // Trajectory Chart with Top Legend
        DrawTrajectoryChart(in initialStep, rows, _session.HitCount, ref _session.HoveredHitIndex);

        ImGui.Spacing();

        if (_session.BottomTab == 0)
            DrawProgressionTable(rows);
        else
            DrawStruggleRollLog();
    }

    public static void DrawTrajectoryChart(in StruggleStepMetrics initialStep, IReadOnlyList<ProgressionHitRow> rows, int currentArenaHit, ref int hoveredHit, float chartHeight = 190f)
    {
        // Top Chart Legend Bar
        ImGui.TextDisabled("Hit-by-Hit State & Probability Curves (0% to 100%):");
        ImGui.SameLine(ImGui.GetContentRegionAvail().X - 560f);
        ImGui.TextColored(VecAmber, "■ Tightness (T)");
        ImGui.SameLine(0, 12);
        ImGui.TextColored(VecRose, "■ Durability (D)");
        ImGui.SameLine(0, 12);
        ImGui.TextColored(VecCyan, "■ Struggle % (P_str)");
        ImGui.SameLine(0, 12);
        ImGui.TextColored(VecEmerald, "■ Slip-Out % (P_slip)");
        ImGui.SameLine(0, 12);
        ImGui.TextColored(VecPurple, $"-- T_slip ({initialStep.SlipThreshold:F1})");

        Vector2 pos = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X;
        Vector2 size = new(width, chartHeight);
        ImGui.InvisibleButton("##TrajectoryChartCanvas", size);
        bool isCanvasHovered = ImGui.IsItemHovered();

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + size, ColBgDeep, 6f);
        drawList.AddRect(pos, pos + size, ColBorder, 6f);

        float padLeft = 36f, padRight = 18f, padTop = 16f, padBottom = 24f;
        float plotW = Math.Max(10f, width - padLeft - padRight);
        float plotH = Math.Max(10f, chartHeight - padTop - padBottom);

        int totalPoints = rows.Count + 1;
        int maxHit = Math.Max(1, rows.Count);

        float XForHit(int h) => pos.X + padLeft + (h / (float)maxHit) * plotW;
        float YForVal(float v) => pos.Y + padTop + ((100f - Math.Clamp(v, 0f, 100f)) * 0.01f) * plotH;

        // Horizontal Grid Lines
        ReadOnlySpan<int> gridVals = [0, 25, 50, 75, 100];
        foreach (int val in gridVals)
        {
            float y = YForVal(val);
            drawList.AddLine(new Vector2(pos.X + padLeft, y), new Vector2(pos.X + width - padRight, y), ColBorder, 1f);
            drawList.AddText(new Vector2(pos.X + 6f, y - 7f), ColSlateMuted, val.ToString());
        }

        // Slip Threshold Dashed Line & Right Label
        if (initialStep.SlipThreshold > 0f)
        {
            float ySlip = YForVal(initialStep.SlipThreshold);
            drawList.AddLine(new Vector2(pos.X + padLeft, ySlip), new Vector2(pos.X + width - padRight, ySlip), ColPurple, 1.5f);
            string slipTxt = $"T_slip = {initialStep.SlipThreshold:F1}";
            Vector2 stSize = ImGui.CalcTextSize(slipTxt);
            drawList.AddText(new Vector2(pos.X + width - padRight - stSize.X - 4f, ySlip - stSize.Y - 2f), ColPurple, slipTxt);
        }

        Span<Vector2> ptsT = stackalloc Vector2[totalPoints];
        Span<Vector2> ptsD = stackalloc Vector2[totalPoints];
        Span<Vector2> ptsPStr = stackalloc Vector2[totalPoints];
        Span<Vector2> ptsPSlip = stackalloc Vector2[totalPoints];

        ptsT[0] = new Vector2(XForHit(0), YForVal(initialStep.Tightness));
        ptsD[0] = new Vector2(XForHit(0), YForVal(initialStep.Integrity));
        ptsPStr[0] = new Vector2(XForHit(0), YForVal(initialStep.StruggleChance * 100f));
        ptsPSlip[0] = new Vector2(XForHit(0), YForVal(initialStep.CurrentSlipChance * 100f));

        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var idx = i + 1;
            var x = XForHit(r.HitNumber);
            ptsT[idx] = new Vector2(x, YForVal(r.EndTightness));
            ptsD[idx] = new Vector2(x, YForVal(r.EndIntegrity));
            ptsPStr[idx] = new Vector2(x, YForVal(r.StruggleChance * 100f));
            ptsPSlip[idx] = new Vector2(x, YForVal(r.PostHitSlipChance * 100f));
        }

        for (var i = 0; i < totalPoints - 1; i++)
        {
            drawList.AddLine(ptsPStr[i], ptsPStr[i + 1], ColCyan, 1.8f);
            drawList.AddLine(ptsPSlip[i], ptsPSlip[i + 1], ColEmerald, 1.8f);
            drawList.AddLine(ptsD[i], ptsD[i + 1], ColRose, 2.2f);
            drawList.AddLine(ptsT[i], ptsT[i + 1], ColAmber, 2.2f);
        }

        var mousePos = ImGui.GetIO().MousePos;
        if (!isCanvasHovered)
            hoveredHit = -1;

        var colHalfWidth = (plotW / maxHit) * 0.5f;

        for (int h = 0; h < totalPoints; h++)
        {
            var x = XForHit(h);
            if (isCanvasHovered && MathF.Abs(mousePos.X - x) <= colHalfWidth)
                hoveredHit = h;

            bool isHighlighted = hoveredHit == h || currentArenaHit == h;
            if (isHighlighted)
            {
                drawList.AddLine(
                    new Vector2(x, pos.Y + padTop),
                    new Vector2(x, pos.Y + chartHeight - padBottom),
                    ColCyan, 1f);
            }

            var radius = isHighlighted ? 4.5f : 3.0f;
            drawList.AddCircleFilled(ptsT[h], radius, ColAmber);
            drawList.AddCircleFilled(ptsD[h], radius, ColRose);
            drawList.AddCircleFilled(ptsPStr[h], radius - 0.5f, ColCyan);
            drawList.AddCircleFilled(ptsPSlip[h], radius - 0.5f, ColEmerald);

            var label = h == 0 ? "Start" : $"H{h}";
            drawList.AddText(new Vector2(x - 8f, pos.Y + chartHeight - padBottom + 4f), ColSlateMuted, label);
        }

        if (isCanvasHovered && hoveredHit > 0 && hoveredHit <= rows.Count)
        {
            var row = rows[hoveredHit - 1];
            using var tt = ImRaii.Tooltip();
            ImGui.TextColored(VecCyan, $"After Hit #{row.HitNumber} (~{row.ExpectedTries:F1} tries)");
            ImGui.Separator();
            ImGui.TextColored(VecAmber, $"Tightness (T): {row.StartTightness:F1} -> {row.EndTightness:F1} (-{row.DeltaTightnessTotal:F2})");
            ImGui.TextColored(VecRose, $"Integrity (D): {row.StartIntegrity:F1} -> {row.EndIntegrity:F1} (-{row.DeltaIntegrity:F2})");
            ImGui.TextColored(VecEmerald, $"Post-Hit Slip Chance: {row.PostHitSlipChance * 100f:F1}%");
            ImGui.TextWrapped(row.Narrative);
        }
    }

    private void DrawProgressionTable(IReadOnlyList<ProgressionHitRow> rows)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp;
        using var table = ImRaii.Table("##EscapeProgressionTable", 8, flags, new Vector2(0f, 240f));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Hit #", ImGuiTableColumnFlags.WidthFixed, 48f);
        ImGui.TableSetupColumn("Start T/D", ImGuiTableColumnFlags.WidthFixed, 78f);
        ImGui.TableSetupColumn("P_str", ImGuiTableColumnFlags.WidthFixed, 95f);
        ImGui.TableSetupColumn("ΔD (M_tear)", ImGuiTableColumnFlags.WidthFixed, 95f);
        ImGui.TableSetupColumn("ΔT (Str+Tear)", ImGuiTableColumnFlags.WidthFixed, 110f);
        ImGui.TableSetupColumn("End T/D", ImGuiTableColumnFlags.WidthFixed, 78f);
        ImGui.TableSetupColumn("P_slip", ImGuiTableColumnFlags.WidthFixed, 68f);
        ImGui.TableSetupColumn("What Happens Physically & Test State", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        foreach (var row in rows)
        {
            using var id = ImRaii.PushId(row.HitNumber);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"Hit {row.HitNumber}");

            ImGui.TableNextColumn();
            ImGui.TextColored(VecAmber, $"{row.StartTightness:F1}");
            ImGui.SameLine(0, 2);
            ImGui.TextUnformatted("/");
            ImGui.SameLine(0, 2);
            ImGui.TextColored(VecRose, $"{row.StartIntegrity:F1}");

            ImGui.TableNextColumn();
            ImGui.TextColored(VecCyan, $"{row.StruggleChance * 100f:F1}% (~{row.ExpectedTries:F0}t)");

            ImGui.TableNextColumn();
            ImGui.TextColored(VecRose, $"-{row.DeltaIntegrity:F2} ({row.TearMultiplier:F1}x)");

            ImGui.TableNextColumn();
            ImGui.TextColored(VecAmber, $"-{row.DeltaTightnessTotal:F2}");
            ImGui.SameLine();
            ImGui.TextColored(VecMuted, $"({row.DeltaTightnessStretch:F1}+{row.DeltaTightnessTear:F1})");

            ImGui.TableNextColumn();
            ImGui.TextColored(VecAmber, $"{row.EndTightness:F1}");
            ImGui.SameLine(0, 2);
            ImGui.TextUnformatted("/");
            ImGui.SameLine(0, 2);
            ImGui.TextColored(VecRose, $"{row.EndIntegrity:F1}");

            ImGui.TableNextColumn();
            if (row.IsBreak)
                ImGui.TextColored(VecRose, "BREAK");
            else if (row.PostHitSlipChance > 0f)
                ImGui.TextColored(VecEmerald, $"{row.PostHitSlipChance * 100f:F1}%");
            else
                ImGui.TextColored(VecMuted, "0.0%");

            ImGui.TableNextColumn();
            if (ImGui.SmallButton($"Load Hit #{row.HitNumber}"))
            {
                _session.LiveTightness = row.EndTightness;
                _session.LiveIntegrity = row.EndIntegrity;
                _session.HitCount = row.HitNumber;
                _session.AttemptCount = (int)MathF.Round(row.HitNumber * row.ExpectedTries);
                if (row.IsBreak)
                {
                    _session.EscapeStatus = EscapeOutcome.EscapedBreak;
                    _session.EscapeTitle = "LOADED BROKEN / UNDONE STATE";
                    _session.EscapeReason = $"Loaded state after Hit #{row.HitNumber} where D={row.EndIntegrity:F1}, T={row.EndTightness:F1}.";
                }
                else
                {
                    _session.EscapeStatus = EscapeOutcome.None;
                }
                _session.LastRoll = null;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(row.Narrative);
        }
    }

    private void DrawStruggleRollLog()
    {
        using var _ = ImRaii.Child("##StruggleRollLogChild", new Vector2(0f, 240f), true);
        if (!_) return;

        if (_session.StruggleLog.Count == 0)
        {
            ImGui.TextDisabled("No manual struggle rolls recorded yet. Click 'STRUGGLE (Roll RNG)' above to inspect individual rolls.");
            return;
        }

        foreach (var entry in _session.StruggleLog)
        {
            ImGui.TextColored(VecMuted, $"[Attempt #{entry.AttemptNumber}]");
            ImGui.SameLine();

            if (entry.IsHit)
            {
                var rollInfo = $"Rolled {entry.StruggleRoll * 100f:F1}% <= {entry.StruggleChance * 100f:F1}%";
                ImGui.TextColored(VecCyan, $"HIT #{entry.HitNumber} ({rollInfo})");
                ImGui.SameLine();
                ImGui.TextUnformatted($"|  T: {entry.StartT:F1} -> {entry.EndT:F1}  |  D: {entry.StartD:F1} -> {entry.EndD:F1}");
            }
            else
            {
                ImGui.TextColored(VecRose, $"FAIL (Rolled {entry.StruggleRoll * 100f:F1}% > {entry.StruggleChance * 100f:F1}%)");
            }

            if (entry.SlipRoll.HasValue)
            {
                ImGui.SameLine();
                ImGui.TextColored(VecEmerald, $"|  Slip Roll: {entry.SlipRoll.Value * 100f:F1}% vs {entry.SlipChance * 100f:F1}%");
            }

            if (entry.Outcome is EscapeOutcome.EscapedBreak or EscapeOutcome.EscapedSlack or EscapeOutcome.EscapedSlip)
            {
                ImGui.SameLine();
                ImGui.TextColored(VecEmerald, $"  [ESCAPED ({entry.Outcome})]");
            }
        }
    }

    private static void DrawDashedCircle(ImDrawListPtr drawList, Vector2 center, float radius, uint color, float thickness, int dashCount, float dutyCycle)
    {
        var stepAngle = MathF.Tau / dashCount;
        var arcAngle = stepAngle * dutyCycle;

        for (var i = 0; i < dashCount; i++)
        {
            var a0 = i * stepAngle;
            var a1 = a0 + arcAngle;
            drawList.PathArcTo(center, radius, a0, a1, 6);
            drawList.PathStroke(color, ImDrawFlags.None, thickness);
        }
    }
}
