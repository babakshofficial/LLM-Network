namespace LlmNetwork;

/// <summary>A zone the panel can offer: the ID to set and the text to show.</summary>
internal sealed record TimeZoneOption(string Id, string Label);

/// <summary>Reads and sets the system time zone using the IDs the platform understands.</summary>
internal interface ITimeZoneService
{
    /// <summary>The system zone as the platform names it: a Windows ID on Windows, an IANA ID elsewhere.</summary>
    string CurrentId();

    /// <summary>The allowed zones this system can switch to, as IDs <see cref="SetAsync"/> accepts.</summary>
    IReadOnlyList<TimeZoneOption> Offer(IEnumerable<string> allowed, string countryCode);

    /// <summary>Whether an ID typed into the allowed list names a zone this system knows.</summary>
    bool IsKnown(string id);

    /// <summary>Sets the system zone and verifies it took effect.</summary>
    Task SetAsync(string id);
}
