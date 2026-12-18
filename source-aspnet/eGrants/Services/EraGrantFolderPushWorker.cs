using eGrants.Models;
using eGrants.Services.Interfaces;

using Microsoft.Extensions.Options;

using Serilog;

namespace eGrants.Services
{
    public class EraGrantFolderPushWorker : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly EraGrantFolderPushOptions _options;

        public EraGrantFolderPushWorker(IServiceProvider serviceProvider, IOptions<EraGrantFolderPushOptions> options)
        {
            _serviceProvider = serviceProvider;
            _options = options?.Value ?? new EraGrantFolderPushOptions();
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var service = scope.ServiceProvider.GetRequiredService<IEraGrantFolderPushService>();
                    var processed = await service.ProcessPendingAsync(stoppingToken);

                    if (processed > 0)
                    {
                        Log.Information("eRA grant-folder push worker processed {ProcessedCount} queued items.", processed);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "eRA grant-folder push worker iteration failed.");
                }

                var interval = TimeSpan.FromMinutes(Math.Max(1, _options.PollingIntervalMinutes));
                await Task.Delay(interval, stoppingToken);
            }
        }
    }
}
