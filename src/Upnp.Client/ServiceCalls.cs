using Upnp.Core;

namespace Upnp.Client;

/// <summary>What the renderer's services have in common.</summary>
internal static class ServiceCalls
{
    public static string Argument(SoapRequest request, string name)
    {
        foreach (var (key, value) in request.Arguments)
            if (key == name)
                return value;
        throw new UpnpException(UpnpErrorCode.InvalidArgs, "Invalid Args");
    }

    // Loading can take longer than a controller waits for an answer. Later failures show in the state.
    public static async Task AnswerAsync(Task command, TimeSpan reply, CancellationToken ct)
    {
        _ = command.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        if (await Task.WhenAny(command, Task.Delay(reply, ct)).ConfigureAwait(false) == command)
            await command.ConfigureAwait(false);
        else
            ct.ThrowIfCancellationRequested();
    }

    public static ActionDescription Action(string name, params ArgumentDescription[] arguments) =>
        new(name, [In("InstanceID", "A_ARG_TYPE_InstanceID"), .. arguments]);

    public static ArgumentDescription In(string name, string variable) => new(name, ArgumentDirection.In, variable);

    public static ArgumentDescription Out(string name, string variable) => new(name, ArgumentDirection.Out, variable);

    public static StateVariable Variable(string name, params string[] allowed) =>
        new(name, "string", false, null, allowed, null);

    public static StateVariable Number(string name, string type) => new(name, type, false, null, [], null);
}
