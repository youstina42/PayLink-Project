using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PayLink.Api.Modules.BillerIntegration.Application.DTOs;
using PayLink.Api.Modules.BillerIntegration.Application.Interfaces;
using PayLink.Api.Modules.BillerIntegration.Presentation;

namespace PayLink.Tests.BillerIntegration.Integration;

public sealed class BillerIntegrationEndpointsTests
{
    private const string Timestamp = "1800000000";
    private const string Signature = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly byte[] RawBody = Encoding.UTF8.GetBytes("{ \"event\" : \"test\" }\n");

    [Theory]
    [InlineData(BillerCallbackProcessingResult.Processed, HttpStatusCode.OK)]
    [InlineData(BillerCallbackProcessingResult.Invalid, HttpStatusCode.BadRequest)]
    [InlineData(BillerCallbackProcessingResult.Unavailable, HttpStatusCode.ServiceUnavailable)]
    public async Task Callback_endpoint_maps_result_and_forwards_request_data_and_cancellation(
        BillerCallbackProcessingResult processorResult,
        HttpStatusCode expectedStatus)
    {
        var processor = new RecordingCallbackProcessor(processorResult);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IBillerCallbackProcessor>(processor);
        await using var application = builder.Build();
        application.Use(async (context, next) =>
        {
            processor.EndpointCancellationToken = context.RequestAborted;
            await next();
        });
        application.MapBillerIntegrationCallbacks();
        await application.StartAsync();
        using var client = application.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/biller-callbacks/topupnet")
        {
            Content = new ByteArrayContent(RawBody)
        };
        request.Headers.TryAddWithoutValidation("X-TopUpNet-Timestamp", Timestamp);
        request.Headers.TryAddWithoutValidation("X-TopUpNet-Signature", Signature);

        using var response = await client.SendAsync(request);

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.NotNull(processor.ReceivedRequest);
        Assert.Equal(Timestamp, processor.ReceivedRequest!.Timestamp);
        Assert.Equal(Signature, processor.ReceivedRequest.Signature);
        Assert.Equal(RawBody, processor.ReceivedRequest.RawBody);
        Assert.Equal(processor.EndpointCancellationToken, processor.ReceivedCancellationToken);
        Assert.True(processor.ReceivedCancellationToken.CanBeCanceled);
    }

    private sealed class RecordingCallbackProcessor(BillerCallbackProcessingResult result)
        : IBillerCallbackProcessor
    {
        public BillerCallbackProcessingRequest? ReceivedRequest { get; private set; }
        public CancellationToken ReceivedCancellationToken { get; private set; }
        public CancellationToken EndpointCancellationToken { get; set; }

        public Task<BillerCallbackProcessingResult> ProcessAsync(
            BillerCallbackProcessingRequest request,
            CancellationToken cancellationToken = default)
        {
            ReceivedRequest = request;
            ReceivedCancellationToken = cancellationToken;
            return Task.FromResult(result);
        }
    }
}
