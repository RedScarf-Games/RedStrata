namespace RedStrata.Hosting;

/// <summary>Result of <see cref="HostedWorld.ReadPlayerRecord"/>.</summary>
public enum PlayerRecordStatus
{
    /// <summary>No record is stored: a new player.</summary>
    Missing,

    /// <summary>The record was read.</summary>
    Found,

    /// <summary>A record exists but its bytes are damaged. The next write moves the file to the "damaged" folder.</summary>
    Damaged,

    /// <summary>A record exists but cannot be read right now, for example because another program holds the file.</summary>
    Unreadable,
}
