namespace OscarWatch.Core.Services;

public enum SettingsProfileError
{
    NameRequired,
    NameDuplicate,
    NotFound,
    Unreadable,
    LastProfile,
    PersistBlocked,
    InUse
}

public sealed class SettingsProfileException : InvalidOperationException
{
    public SettingsProfileException(SettingsProfileError error, string message)
        : base(message)
    {
        Error = error;
    }

    public SettingsProfileError Error { get; }
}
