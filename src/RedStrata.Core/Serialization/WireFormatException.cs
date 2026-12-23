using System;

namespace RedStrata.Core.Serialization;

/// <summary>Thrown when encoded data is truncated, malformed or exceeds a declared bound.</summary>
public sealed class WireFormatException : Exception
{
    public WireFormatException(string message) : base(message) { }
}
