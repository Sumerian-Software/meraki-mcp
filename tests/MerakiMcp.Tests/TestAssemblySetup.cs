using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using MerakiMcp.Modules.Common.Models;

namespace MerakiMcp.Tests;

internal static class TestAssemblySetup {
    [ModuleInitializer]
    internal static void Init() {
        AppSettings.UserSecrets = new ConfigurationBuilder().Build();
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MERAKI_DPKEY_SECRET"))) {
            Environment.SetEnvironmentVariable("MERAKI_DPKEY_SECRET", "test-key-ring-secret-0123456789abcdef0123");
        }
    }
}
