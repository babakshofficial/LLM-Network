namespace LlmNetwork;

internal sealed record ActivityEntry(DateTimeOffset Time, string Key, object[] Arguments)
{
    public string Text(Localization language)
    {
        object[] arguments = Key is "LayerEnabled" or "LayerDisabled" or "LayerError"
            ? [language[(string)Arguments[0]], .. Arguments.Skip(1)]
            : Arguments;
        return $"[{Time:HH:mm:ss}]  {language.Format(Key, arguments)}";
    }
}
