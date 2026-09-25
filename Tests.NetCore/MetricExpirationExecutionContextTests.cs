using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Prometheus.Tests;

[TestClass]
public sealed class MetricExpirationExecutionContextTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Reaper_DoesNotRetainMeasurementExecutionContext(bool flowAlreadySuppressed)
    {
        // Arrange
        var registry = Metrics.NewCustomRegistry();
        var factory = Metrics.WithCustomRegistry(registry).WithManagedLifetime(TimeSpan.FromHours(24));
        var handle = (ManagedLifetimeCounter)factory.CreateCounter("context_test", "", Array.Empty<string>());
        var delayer = new ControlledDelayer();
        handle.Delayer = delayer;

        try
        {
            // Act
            var reference = RecordWithAmbientState(handle, flowAlreadySuppressed);
            await delayer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            // Assert
            Assert.IsFalse(delayer.Release.Task.IsCompleted, "The reaper must still be waiting for expiration.");
            Assert.IsFalse(reference.IsAlive, "Metric expiration must not retain the first measurement's ambient state.");
            Assert.IsFalse(ExecutionContext.IsFlowSuppressed(), "Starting the reaper must preserve the caller's flow state.");
            GC.KeepAlive(handle);
        }
        finally
        {
            handle.SetAllKeepaliveTimestampsToDistantPast();
            delayer.Release.TrySetResult(true);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RecordWithAmbientState(ManagedLifetimeCounter handle, bool flowAlreadySuppressed)
    {
        var ambient = new AsyncLocal<object>();
        var state = new object();
        var reference = new WeakReference(state);
        ambient.Value = state;

        try
        {
            if (flowAlreadySuppressed)
            {
                using (ExecutionContext.SuppressFlow())
                    handle.WithLease(counter => counter.Inc());
            }
            else
                handle.WithLease(counter => counter.Inc());
        }
        finally
        {
            ambient.Value = null;
        }

        return reference;
    }

    private sealed class ControlledDelayer : IDelayer
    {
        public readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Delay(TimeSpan duration)
        {
            Entered.TrySetResult(true);
            return Release.Task;
        }

        public Task Delay(TimeSpan duration, CancellationToken cancel) => Delay(duration).WaitAsync(cancel);
    }
}
