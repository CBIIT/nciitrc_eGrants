using System.Linq;

using eGrants.Services;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Xunit;

namespace eGrants.Tests.Integration
{
    [Collection(SmokeTestCollection.Name)]
    public class EraGrantFolderQueueHostTests
    {
        [Fact]
        public void WebHost_DoesNotRegisterThePushWorker()
        {
            var services = SmokeTestHost.Factory.Services;

            Assert.DoesNotContain(services.GetServices<IHostedService>(), service => service is EraGrantFolderPushWorker);
        }
    }
}
