namespace Headroom.Core;

/// <summary>How strongly Headroom steps in: the frame rate it defends and how full graphics memory may get.</summary>
/// <param name="TargetFps">Hiding starts below this frame rate (or below 90% of this PC's recent best, if that is lower).</param>
/// <param name="MemoryLimit">Hiding starts when the game uses more than this share of its graphics memory budget.</param>
internal sealed record Level(string Id, string Label, float TargetFps, float MemoryLimit, string Tooltip)
{
    public const string CustomId = "custom";
    /// <summary>Mild since 0.4.9: after a new install Headroom first steps in only where the game clearly struggles.</summary>
    public const string DefaultId = "mild";

    /// <summary>
    /// The frame rates are half, three quarters and all of the usual 60 fps cap. The memory limits leave room for what
    /// graphics memory may grow by before Headroom reacts (15 s over the limit, then a hide): in Headroom's logs of
    /// 2026-12-07 to 2026-12-19, with memory at 75 % of the budget or more, it grew within 20 s by at most 4.1 % of the
    /// budget in 9 cases of 10 (Mild), 6.9 % in 19 of 20 (Medium) and 13.9 % in 99 of 100 (Strong).
    /// </summary>
    public static readonly IReadOnlyList<Level> Presets =
    [
        new(DefaultId, "Mild", 30f, 0.96f, "Hides only under 30 fps or with graphics memory 96% full."),
        new("medium", "Medium", 45f, 0.93f, "Hides under 45 fps or above 93% graphics memory."),
        new("strong", "Strong", 60f, 0.86f, "Hides under 60 fps or above 86% graphics memory, so more people go."),
    ];

    public const float MinFps = 20f;
    public const float MaxFps = 240f;
    public const float MinMemory = 0.5f;
    public const float MaxMemory = 0.98f;

    /// <summary>The level for a saved id; an unknown id gives the default. Custom values are clamped to sane ranges.</summary>
    public static Level Resolve(string? id, float customFps, float customMemory)
    {
        if (id == CustomId)
        {
            var fps = float.IsFinite(customFps) ? Math.Clamp(customFps, MinFps, MaxFps) : 45f;
            var memory = float.IsFinite(customMemory) ? Math.Clamp(customMemory, MinMemory, MaxMemory) : 0.93f;
            return new Level(CustomId, "Custom", fps, memory, "Your own frame rate and memory limit.");
        }
        return Presets.FirstOrDefault(l => l.Id == id) ?? Presets.First(l => l.Id == DefaultId);
    }
}
