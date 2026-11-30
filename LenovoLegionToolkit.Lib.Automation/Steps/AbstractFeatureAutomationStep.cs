using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.Messaging;
using LenovoLegionToolkit.Lib.Messaging.Messages;

namespace LenovoLegionToolkit.Lib.Automation.Steps;

public abstract class AbstractFeatureAutomationStep<T>(T state)
    : IAutomationStep<T> where T : struct
{
    // Resolved on first use, so a step can be built without the container (Round F8 recipes and their tests). The feature is a singleton.
    private IFeature<T>? _featureInstance;
    private IFeature<T> Feature => _featureInstance ??= IoCContainer.Resolve<IFeature<T>>();

    public T State { get; } = state;

    public Task<bool> IsSupportedAsync() => Feature.IsSupportedAsync();

    public virtual async Task RunAsync(AutomationContext context, AutomationEnvironment environment,
        CancellationToken token)
    {
        var currentState = await Feature.GetStateAsync().ConfigureAwait(false);
        if (!State.Equals(currentState))
            await Feature.SetStateAsync(State).ConfigureAwait(false);
        MessagingCenter.Publish(new FeatureStateMessage<T>(State));
    }

    public Task<T[]> GetAllStatesAsync() => Feature.GetAllStatesAsync();

    public abstract IAutomationStep DeepCopy();
}
