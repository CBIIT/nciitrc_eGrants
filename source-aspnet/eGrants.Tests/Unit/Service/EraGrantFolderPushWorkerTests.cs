using System;
using System.Threading;
using System.Threading.Tasks;

using eGrants.Models;
using eGrants.Services;
using eGrants.Services.Interfaces;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Moq;

using Xunit;

namespace eGrants.Tests.Unit.Service
{
    public class EraGrantFolderPushWorkerTests
    {
        [Fact]
        public async Task Worker_Invokes_ProcessPending_On_Service()
        {
            var pushService = new Mock<IEraGrantFolderPushService>();
            pushService
                .Setup(s => s.ProcessPendingAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(1);

            var services = new ServiceCollection();
            services.AddScoped(_ => pushService.Object);
            using var provider = services.BuildServiceProvider();

            var options = Options.Create(new EraGrantFolderPushOptions
            {
                PollingIntervalMinutes = 60
            });

            var worker = new EraGrantFolderPushWorker(provider, options);

            await worker.StartAsync(CancellationToken.None);
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            await worker.StopAsync(CancellationToken.None);

            pushService.Verify(s => s.ProcessPendingAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }

        [Fact]
        public async Task Worker_Continues_When_Service_Throws()
        {
            var pushService = new Mock<IEraGrantFolderPushService>();
            pushService
                .Setup(s => s.ProcessPendingAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("test exception"));

            var services = new ServiceCollection();
            services.AddScoped(_ => pushService.Object);
            using var provider = services.BuildServiceProvider();

            var options = Options.Create(new EraGrantFolderPushOptions
            {
                PollingIntervalMinutes = 60
            });

            var worker = new EraGrantFolderPushWorker(provider, options);

            await worker.StartAsync(CancellationToken.None);
            await Task.Delay(TimeSpan.FromMilliseconds(200));
            await worker.StopAsync(CancellationToken.None);

            pushService.Verify(s => s.ProcessPendingAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        }
    }
}
