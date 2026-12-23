namespace RedStrata.Hosting;

/// <summary>Selects which regions <see cref="HostedWorld.SaveAll(SaveMode)"/> writes.</summary>
public enum SaveMode
{
    /// <summary>Writes only regions that changed since their last save, never-saved regions, and regions whose persistent entities changed.</summary>
    Incremental,

    /// <summary>Writes every loaded region regardless of change state.</summary>
    Full,
}
