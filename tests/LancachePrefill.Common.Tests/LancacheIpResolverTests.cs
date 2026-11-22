namespace LancachePrefill.Common.Tests;

public sealed class LancacheIpResolverTests
{
    [Theory]
    [InlineData("172.16.2.104")]
    [InlineData("172.21.0.1")]
    public void BuildRunProbeRequest_TagsTheHeartbeatWithTheRun(string lancacheAddress)
    {
        var operationId = Guid.NewGuid().ToString("D");
        using var request = LancacheIpResolver.BuildRunProbeRequest(lancacheAddress, "lancache.steamcontent.com", operationId);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"http://{lancacheAddress}/lancache-heartbeat", request.RequestUri!.ToString());
        Assert.Empty(request.RequestUri.Query);
        Assert.Equal("lancache.steamcontent.com", request.Headers.Host);
        Assert.Equal($"lancache-prefill-run/{operationId}", Assert.Single(request.Headers.GetValues("User-Agent")));
    }
}
