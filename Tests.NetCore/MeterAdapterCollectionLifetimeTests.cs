using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SDM = System.Diagnostics.Metrics;

namespace Prometheus.Tests;

[TestClass]
public sealed class MeterAdapterCollectionLifetimeTests
{
    [TestMethod]
    public void Dispose_ReleasesAdapterWhileRegistryRemainsAlive()
    {
        // Arrange
        var registry = Metrics.NewCustomRegistry();

        // Act
        var reference = CreateDisposedAdapter(registry);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Assert
        Assert.IsFalse(reference.IsAlive, "A registry must not retain a disposed adapter through its before-collect callback.");
        GC.KeepAlive(registry);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateDisposedAdapter(CollectorRegistry registry)
    {
        var adapter = MeterAdapter.StartListening(new MeterAdapterOptions
        {
            Registry = registry,
            MetricFactory = null,
            InstrumentFilterPredicate = _ => false
        });
        adapter.Dispose();
        adapter.Dispose();
        return new WeakReference(adapter);
    }

    [TestMethod]
    public async Task Dispose_DoesNotWaitForAcceptedObservableCallback()
    {
        // Arrange
        using var meter = new SDM.Meter("concurrent_disposal");
        var registry = Metrics.NewCustomRegistry();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var calls = 0;
        meter.CreateObservableGauge("value", () =>
        {
            Interlocked.Increment(ref calls);
            entered.Set();
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)), "The test did not release the observable callback.");
            return 19;
        });
        using var adapter = StartAdapter(meter, registry);
        var collection = Task.Run(() => Export(registry));

        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)), "The observable callback did not start.");

            // Act
            await Task.Run(adapter.Dispose).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.Set();
        }

        // Assert
        var text = await collection.WaitAsync(TimeSpan.FromSeconds(10));
        StringAssert.Contains(text, "concurrent_disposal_value 19");
        await Export(registry);
        Assert.AreEqual(1, calls, "Collection after disposal must not invoke the observable callback again.");
    }

    [TestMethod]
    public async Task Dispose_FromObservableCallback_PreservesAcceptedMeasurement()
    {
        // Arrange
        using var meter = new SDM.Meter("reentrant_disposal");
        var registry = Metrics.NewCustomRegistry();
        using var adapter = StartAdapter(meter, registry);
        var calls = 0;
        meter.CreateObservableGauge("value", () =>
        {
            Interlocked.Increment(ref calls);
            adapter.Dispose();
            return 23;
        });

        // Act
        var text = await Task.Run(() => Export(registry)).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        StringAssert.Contains(text, "reentrant_disposal_value 23");
        await Export(registry);
        Assert.AreEqual(1, calls);
    }

    private static IDisposable StartAdapter(SDM.Meter meter, CollectorRegistry registry) =>
        MeterAdapter.StartListening(new MeterAdapterOptions
        {
            Registry = registry,
            MetricFactory = null,
            InstrumentFilterPredicate = instrument => instrument.Meter == meter
        });

    private static async Task<string> Export(CollectorRegistry registry)
    {
        using var stream = new MemoryStream();
        await registry.CollectAndExportAsTextAsync(stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
