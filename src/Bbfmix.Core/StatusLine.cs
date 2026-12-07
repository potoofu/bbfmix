namespace Bbfmix.Core;

/// <summary>How a status line reads: fine, a problem, or something optional that is missing.</summary>
public enum StatusLevel
{
    Ok,
    Problem,
    Optional,
}

/// <summary>One line of a status report (<c>bbfmix mode</c>, <c>bbfmix pw status</c>, the Setup screen).</summary>
public readonly record struct StatusLine(string Text, StatusLevel Level);
