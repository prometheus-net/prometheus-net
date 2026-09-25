using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Globalization;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Prometheus.Tests
{
    [TestClass]
    public sealed class CollectorRegistryTests
    {
        [TestMethod]
        public async Task BeforeCollect_DisposingRegistrationPreservesDuplicateCallbacks()
        {
            // Arrange
            var registry = Metrics.NewCustomRegistry();
            var calls = 0;
            Action callback = () => calls++;
            registry.AddBeforeCollectCallback(callback);
            registry.AddBeforeCollectCallback(callback);
            var registration = registry.RegisterBeforeCollectCallback(callback);
            await registry.CollectAndExportAsTextAsync(Stream.Null);
            Assert.AreEqual(3, calls);

            // Act
            registration.Dispose();
            registration.Dispose();
            await registry.CollectAndExportAsTextAsync(Stream.Null);

            // Assert
            Assert.AreEqual(5, calls, "Disposing one registration must leave the other two registrations of the same delegate intact.");
        }

        [TestMethod]
        public async Task ExportAsText_ExportsExpectedData()
        {
            var registry = Metrics.NewCustomRegistry();
            var factory = Metrics.WithCustomRegistry(registry);

            const string canary = "sb64v77";
            const double canaryValue = 64835.83;

            var gauge = factory.CreateGauge(canary, "");
            gauge.Set(canaryValue);

            var stream = new MemoryStream();
            await registry.CollectAndExportAsTextAsync(stream);

            stream.Position = 0;
            var text = new StreamReader(stream).ReadToEnd();

            StringAssert.Contains(text, canary);
            StringAssert.Contains(text, canaryValue.ToString(CultureInfo.InvariantCulture));
        }
    }
}
