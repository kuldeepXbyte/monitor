using NexGuard.Agent;
using NexGuard.Agent.Collectors;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "NexGuardAgent");
builder.Services.AddSystemd();

var options = builder.Configuration.GetSection(AgentOptions.Section).Get<AgentOptions>() ?? new AgentOptions();
if (!Uri.TryCreate(options.ServerUrl, UriKind.Absolute, out var server) || server.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(options.ApiKey))
{
    Console.Error.WriteLine("NexGuard.Agent is not configured. Set Agent__ServerUrl (e.g. https://nexguard.example.com) and Agent__ApiKey (an application API key), " +
                            "or edit appsettings.json next to the program.");
    return 2;
}

builder.Services.AddSingleton(options);
builder.Services.AddHttpClient("nexguard", c =>
{
    c.BaseAddress = server;
    c.Timeout = TimeSpan.FromSeconds(20);
    c.DefaultRequestHeaders.Add("X-API-Key", options.ApiKey);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("NexGuard-Agent/1");
});
builder.Services.AddHttpClient("checks", c => c.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<Reporter>();
builder.Services.AddSingleton<HostCollector>();
builder.Services.AddSingleton<ServiceChecks>();
builder.Services.AddSingleton<DockerCollector>();
builder.Services.AddSingleton<KubernetesCollector>();
builder.Services.AddHostedService<HostWorker>();
builder.Services.AddHostedService<KubernetesWorker>();

await builder.Build().RunAsync();
return 0;
