using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Hosting;

var appConfig = AppConfig.LoadFromEnvironment();
var startedAt = DateTime.UtcNow;
var logFormat = (AppSettings.Get("LOG_FORMAT") ?? "text").ToLowerInvariant();

return args.Contains("--http")
    ? await HttpHost.RunAsync(args, appConfig, startedAt, logFormat).ConfigureAwait(false)
    : await StdioHost.RunAsync(args, appConfig, startedAt, logFormat).ConfigureAwait(false);
