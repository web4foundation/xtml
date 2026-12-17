using Xtml.Runtime;
using Xtml.Templating;
using Xtml.WebSocket.JsonRpc;

namespace Xtml.WebSocket.BrowserApis;

internal ref struct KeyholesClient<T>(Bridge<T> bridge, JsonRpcWriter.Batch batch)
    : IKeyholesClient where T : struct, IView
{
    void IKeyholesClient.SetValue(byte[] key, in Keyhole keyhole) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].setValue"))
        .Param(in keyhole)
        .AsNotification(allowCourtesyFlush: false);

    void IKeyholesClient.SetValue(byte[] key, Span<Keyhole> keyholes) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].setValue"))
        .Param(keyholes)
        .AsNotification(allowCourtesyFlush: false);

    void IKeyholesClient.SetNode(Keyhole[] snapshot, byte[] key, Span<Keyhole> keyholes) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].setNode"))
        .Param(keyholes, snapshot, bridge.RootEventListeners)
        .AsNotification(allowCourtesyFlush: false);

    void IKeyholesClient.SetNode(Keyhole[] snapshot, byte[] key, Span<Keyhole> keyholes, ValueTuple<string, byte[]> viewTransitionName) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].setNode"))
        .Param(keyholes, snapshot, bridge.RootEventListeners)
        .Param(viewTransitionName)
        .AsNotification(allowCourtesyFlush: false);

    void IKeyholesClient.SetNode(Keyhole[] snapshot, byte[] key, Span<Keyhole> keyholes, ValueTuple<string, int> viewTransitionNameNew, ValueTuple<string, int> viewTransitionNameOld) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].setNode"))
        .Param(keyholes, snapshot, bridge.RootEventListeners)
        .Param(viewTransitionNameNew)
        .Param(viewTransitionNameOld)
        .AsNotification(allowCourtesyFlush: false);

    void IKeyholesClient.PushNode(Keyhole[] snapshot, byte[] key, Span<Keyhole> keyholes, byte[] newKey) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].pushNode"))
        .Param(keyholes, snapshot, bridge.RootEventListeners)
        .Param(newKey)
        .AsNotification(allowCourtesyFlush: false);

    void IKeyholesClient.PushNode(Keyhole[] snapshot, byte[] key, Span<Keyhole> keyholes, byte[] newKey, ValueTuple<string, int> viewTransitionName) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].pushNode"))
        .Param(keyholes, snapshot, bridge.RootEventListeners)
        .Param(newKey)
        .Param(viewTransitionName)
        .AsNotification(allowCourtesyFlush: false);

    void IKeyholesClient.PopNode(byte[] key) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].popNode"))
        .AsNotification(allowCourtesyFlush: false);
    
    void IKeyholesClient.PopNode(byte[] key, ValueTuple<string, int> viewTransitionName) => JsonRpcWriter
        .Current(bridge, batch)
        .Method(("keyholes['", key, "'].popNode"))
        .Param(viewTransitionName)
        .AsNotification(allowCourtesyFlush: false);
}
