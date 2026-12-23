using System.Threading;
using System.Threading.Tasks;

namespace RedStrata.Mcp.Transports;

/// <summary>A transport that carries MCP messages between a client and an <see cref="Server.McpServer"/>.</summary>
public interface IMcpTransport
{
    /// <summary>Starts serving. Returns once the transport is running.</summary>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>Stops serving and releases resources.</summary>
    Task StopAsync();

    /// <summary>Completes when the transport has stopped (input ended, or stopped by the host).</summary>
    Task Completion { get; }
}
