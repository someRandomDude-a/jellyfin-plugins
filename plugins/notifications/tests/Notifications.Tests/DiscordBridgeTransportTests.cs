using DiscordBridge.Api;
using Jellyfin.Plugin.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using AccountHub.Notifications;
using AccountHub.Api;
using Microsoft.AspNetCore.DataProtection;

namespace Notifications.Tests;

public sealed class DiscordBridgeTransportTests
{
    private sealed class DeadlineClock : TimeProvider {
        public Action? Expire { get; private set; }
        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period){Assert.Equal(TimeSpan.FromSeconds(25),dueTime);Expire=()=>callback(state);return new TimerHandle();}
        private sealed class TimerHandle : ITimer { public bool Change(TimeSpan dueTime,TimeSpan period)=>true;public void Dispose(){}public ValueTask DisposeAsync()=>ValueTask.CompletedTask; }
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task NativeTransportPreservesBridgeRetryPolicy(bool retryable){
        using var services=new ServiceCollection().AddKeyedSingleton<Func<string,CancellationToken,Task<string>>>(DiscordBridgeClient.ServiceKey,(_,_)=> (_,_)=>Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new{apiVersion="1",ok=false,error=new{code=retryable?"unavailable":"denied",retryable}}))).BuildServiceProvider();
        var result=await new BridgeTransport(new DiscordBridgeClient(services)).SendAsync("123456789",true,"Synthetic",Guid.NewGuid().ToString(),default);
        Assert.False(result.Delivered);Assert.Equal(retryable,result.Retryable);
    }
    private static ServiceProvider Provider(Func<string,CancellationToken,Task<string>> handler)=>new ServiceCollection().AddKeyedSingleton<Func<string,CancellationToken,Task<string>>>(DiscordBridgeClient.ServiceKey,(_,_)=>handler).BuildServiceProvider();
    [Theory][InlineData("uncertain")][InlineData("throw")][InlineData("sync-throw")][InlineData("cancel")][InlineData("json")][InlineData("oversize")][InlineData("version")][InlineData("array")][InlineData("error-shape")][InlineData("success-shape")][InlineData("unknown")][InlineData("contradictory")]
    public async Task AmbiguousBridgeRepliesStayHeldAcrossRestart(string mode){
        var calls=0;
        using var services=Provider((_,_)=>{calls++;if(mode=="sync-throw")throw new InvalidOperationException();return mode switch{
            "throw"=>Task.FromException<string>(new InvalidOperationException()),
            "cancel"=>Task.FromCanceled<string>(new CancellationToken(true)),
            "json"=>Task.FromResult("{"),"oversize"=>Task.FromResult(new string('x',65537)),
            "version"=>Task.FromResult("{\"apiVersion\":\"2\",\"ok\":true}"),
            "array"=>Task.FromResult("[]"),
            "error-shape"=>Task.FromResult("{\"apiVersion\":\"1\",\"ok\":false,\"error\":[]}"),
            "success-shape"=>Task.FromResult("{\"apiVersion\":\"1\",\"ok\":true}"),
            _=>Task.FromResult(System.Text.Json.JsonSerializer.Serialize(new{apiVersion="1",ok=false,error=new{code=mode=="unknown"?"unknown":mode=="contradictory"?"denied":"outcome_uncertain",retryable=mode=="contradictory"}}))
        };});
        var root=Path.Combine(Path.GetTempPath(),"opencode","bridge-outcome-tests",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var options=new NotificationOptions{DatabasePath=Path.Combine(root,"notifications.db")};var keys=DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root,"keys")));var store=new NotificationStore(options,keys,TimeProvider.System);
        var user=Guid.NewGuid();var entry=new NotificationEvent(1,Guid.NewGuid(),"deletion-queue","proposal.updated","info","Synthetic","Synthetic",[],true,DateTimeOffset.UtcNow);
        store.Accept(entry,"synthetic-hash",[(user,true,new Route[]{new("channel","*","*","discord","123456789")},(string?)null)],false);
        var claim=store.Claim()!;var transport=new BridgeTransport(new DiscordBridgeClient(services));var result=await transport.SendAsync(claim.Route.Destination,false,"Synthetic",claim.Id.ToString(),default);
        Assert.False(result.Delivered);Assert.False(result.Retryable);Assert.Equal("delivery_uncertain",result.Error);store.Complete(claim,result);
        var reopened=new NotificationStore(options,keys,TimeProvider.System);Assert.False(reopened.Retry(claim.Id));Assert.Null(reopened.Claim());Assert.Equal(1,calls);
        Assert.Contains("delivery_uncertain",Contract.Serialize(reopened.Deliveries(0,10)));
    }
    [Fact]public async Task AbsentAndBusyHandlersAreProvenPreInvocationAndRetryable(){
        using var absent=new ServiceCollection().BuildServiceProvider();Assert.True((await new BridgeTransport(new DiscordBridgeClient(absent)).SendAsync("123456789",true,"Synthetic",Guid.NewGuid().ToString(),default)).Retryable);
        var pending=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;using var services=Provider((_,_)=>{calls++;return pending.Task;});var transport=new BridgeTransport(new DiscordBridgeClient(services));
        var first=transport.SendAsync("123456789",true,"Synthetic",Guid.NewGuid().ToString(),default);
        Assert.True((await transport.SendAsync("123456789",true,"Synthetic",Guid.NewGuid().ToString(),default)).Retryable);Assert.Equal(1,calls);
        pending.SetResult("{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"delivered\":true}}");Assert.True((await first).Delivered);
    }
    [Fact]public async Task CallerCancellationDoesNotAllowAnotherInvocationWhileHandlerIsOutstanding(){
        var pending=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;using var services=Provider((_,_)=>{calls++;return pending.Task;});var transport=new BridgeTransport(new DiscordBridgeClient(services));
        using var ct=new CancellationTokenSource();var first=transport.SendAsync("123456789",true,"Synthetic",Guid.NewGuid().ToString(),ct.Token);ct.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>first);
        Assert.True((await transport.SendAsync("123456789",true,"Synthetic",Guid.NewGuid().ToString(),default)).Retryable);Assert.Equal(1,calls);
        pending.SetResult("{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"delivered\":true}}");
    }
    [Fact]public async Task TimedOutHandlerStaysUncertainAndOutstandingWorkIsNotReinvoked(){
        var clock=new DeadlineClock();var pending=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;
        using var services=Provider((_,_)=>{calls++;return pending.Task;});var transport=new BridgeTransport(new DiscordBridgeClient(services,clock));
        var sending=transport.SendAsync("123456789",true,"Synthetic",Guid.NewGuid().ToString(),default);clock.Expire!();var result=await sending;
        Assert.False(result.Retryable);Assert.Equal("delivery_uncertain",result.Error);
        Assert.True((await transport.SendAsync("123456789",true,"Synthetic",Guid.NewGuid().ToString(),default)).Retryable);Assert.Equal(1,calls);
        pending.SetResult("{\"apiVersion\":\"1\",\"ok\":true,\"data\":{\"delivered\":true}}");
    }
}
