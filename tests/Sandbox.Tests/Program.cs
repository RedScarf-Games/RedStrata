using RedStrata.Testing;

namespace Sandbox.Tests;

/// <summary>Entry point for the Sandbox sample tests.</summary>
public static class Program
{
    /// <summary>Runs every [Test] in this assembly.</summary>
    public static int Main(string[] args) => TestRunner.Run(typeof(Program).Assembly, args);
}
