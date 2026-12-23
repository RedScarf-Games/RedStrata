using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using RedStrata.Core.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Server.BuiltIn;
using RedStrata.Server.Config;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>CLI-adjacent checks: the create-config template and the built-in sandbox world.</summary>
/// <remarks>
/// Argument parsing is covered by ServerCliArgsTests.
/// </remarks>
public sealed class ServerCli
{
    [Test]
    public void CreateConfigTemplateLoadsWithoutErrors()
    {
        var diags = new List<ConfigDiagnostic>();
        ServerConfig? config = ServerConfigLoader.Parse(ServerConfigLoader.DefaultText(), diags);

        Assert.True(config is not null, "default create-config text must parse");
        foreach (ConfigDiagnostic d in diags)
        {
            Assert.True(d.Severity != ConfigSeverity.Error, $"unexpected config error at {d.Path}: {d.Message}");
        }
        Assert.Equal(65536L, config!.EntityBudgetBytes, "template budget must match the server clamp");
    }

    [Test]
    public void SandboxDefaultsBuildsHostedWorldThatTicks()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "rs-server-cli-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(baseDir);
            var diags = new List<ConfigDiagnostic>();
            ServerConfig config = ServerConfigLoader.Parse(ServerConfigLoader.DefaultText(), diags)!;

            HostedWorldOptions options = SandboxDefaults.CreateHostedWorld(config, baseDir, new PhysicalFileSystem());
            Assert.True(options.RegionOf is not null, "sandbox world must supply RegionOf for entity persistence");

            using var world = new HostedWorld(options);
            world.SetFocus(new[] { new Double3(0.5, 96.0, 0.5) });
            for (int i = 0; i < 3; i++)
            {
                world.Tick();
            }
            world.SaveAll();
        }
        finally
        {
            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, recursive: true);
            }
        }
    }
}
