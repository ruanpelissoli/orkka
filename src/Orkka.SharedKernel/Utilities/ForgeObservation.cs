namespace Orkka.SharedKernel.Utilities;

/// <summary>Small, provider-independent result. Never persist the raw CLI response.</summary>
public sealed record ForgeObservation(string State, DateTimeOffset? MergedAt = null,
    string? Head = null, string? Feedback = null);
