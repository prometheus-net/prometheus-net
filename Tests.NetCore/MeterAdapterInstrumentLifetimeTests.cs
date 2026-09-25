using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SDM = System.Diagnostics.Metrics;

namespace Prometheus.Tests;

[TestClass]
public sealed class MeterAdapterInstrumentLifetimeTests
{
    [TestMethod]
    public void DisposedMeter_DoesNotRemainRootedByInstrumentMetadata()
    {
        // Arrange
        var meterName = Guid.NewGuid().ToString("N");
        var registry = Metrics.NewCustomRegistry();
        using var adapter = MeterAdapter.StartListening(new MeterAdapterOptions
        {
            Registry = registry,
            MetricFactory = Metrics.WithCustomRegistry(registry),
            InstrumentFilterPredicate = instrument => instrument.Meter.Name == meterName
        });

        // Act
        var references = CreateDisposedMeter(meterName);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Assert
        foreach (var reference in references)
            Assert.IsFalse(reference.IsAlive, "Instrument metadata must not keep a disposed meter or its observable callback alive.");

        GC.KeepAlive(adapter);
        GC.KeepAlive(registry);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] CreateDisposedMeter(string name)
    {
        using var meter = new SDM.Meter(name);
        var state = new ObservableState();
        var instrument = meter.CreateObservableGauge("value", state.Read);

        // Do not collect measurements: this isolates metadata retention from metric expiration.
        return new[] { new WeakReference(meter), new WeakReference(instrument), new WeakReference(state) };
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DisposingOneAdapter_PreservesOtherAdaptersMetadata(bool disposeFirstCreated)
    {
        // Arrange
        using var meter = new SDM.Meter("metadata_test");
        var counter = meter.CreateCounter<int>("requests", unit: "items", description: "Recorded requests");
        var firstRegistry = Metrics.NewCustomRegistry();
        var secondRegistry = Metrics.NewCustomRegistry();
        using var first = StartAdapter(meter, firstRegistry);
        using var second = StartAdapter(meter, secondRegistry);
        counter.Add(1);

        // Act
        (disposeFirstCreated ? first : second).Dispose();
        counter.Add(2, new KeyValuePair<string, object>("status", "new"));
        var remainingRegistry = disposeFirstCreated ? secondRegistry : firstRegistry;
        using var output = new MemoryStream();
        await remainingRegistry.CollectAndExportAsTextAsync(output);
        var text = Encoding.UTF8.GetString(output.ToArray());

        // Assert
        StringAssert.Contains(text, "# HELP metadata_test_requests (items) Recorded requests (Counter`1)");
        StringAssert.Contains(text, "metadata_test_requests{status=\"new\"} 2");
    }

    private static IDisposable StartAdapter(SDM.Meter meter, CollectorRegistry registry) =>
        MeterAdapter.StartListening(new MeterAdapterOptions
        {
            Registry = registry,
            MetricFactory = Metrics.WithCustomRegistry(registry),
            InstrumentFilterPredicate = instrument => instrument.Meter == meter
        });

    private sealed class ObservableState
    {
        public int Read() => 42;
    }
}
