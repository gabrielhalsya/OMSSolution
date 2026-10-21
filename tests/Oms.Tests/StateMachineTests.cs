using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Oms.Application.DTOs.Orders;
using Oms.Domain.Entities;
using Oms.Domain.Enums;
using Oms.Domain.Exceptions;
using Oms.Infrastructure.Persistence;

namespace Oms.Tests;

public class StateMachineTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public StateMachineTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData(OrderStatus.Pending, OrderStatus.Confirmed, true)]
    [InlineData(OrderStatus.Pending, OrderStatus.Cancelled, true)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Shipped, true)]
    [InlineData(OrderStatus.Confirmed, OrderStatus.Cancelled, true)]
    [InlineData(OrderStatus.Shipped, OrderStatus.Delivered, true)]
    [InlineData(OrderStatus.Pending, OrderStatus.Delivered, false)] // Illegal skip
    [InlineData(OrderStatus.Pending, OrderStatus.Shipped, false)]   // Illegal skip
    [InlineData(OrderStatus.Shipped, OrderStatus.Cancelled, false)] // Cannot cancel shipped order
    [InlineData(OrderStatus.Delivered, OrderStatus.Cancelled, false)] // Terminal state
    [InlineData(OrderStatus.Cancelled, OrderStatus.Pending, false)]  // Terminal state
    [InlineData(OrderStatus.Cancelled, OrderStatus.Confirmed, false)] // Terminal state
    public void DomainStateMachine_ValidatesTransitionsStrictly(OrderStatus current, OrderStatus target, bool expectedValid)
    {
        // Arrange
        var items = new List<OrderItem>
        {
            new(Guid.NewGuid(), Guid.NewGuid(), "Test Item", 50m, 1)
        };
        var order = new Order(Guid.NewGuid(), Guid.NewGuid(), "Address", items);

        // Transition order to the starting test state
        if (current == OrderStatus.Confirmed)
        {
            order.TransitionTo(OrderStatus.Confirmed);
        }
        else if (current == OrderStatus.Shipped)
        {
            order.TransitionTo(OrderStatus.Confirmed);
            order.TransitionTo(OrderStatus.Shipped);
        }
        else if (current == OrderStatus.Delivered)
        {
            order.TransitionTo(OrderStatus.Confirmed);
            order.TransitionTo(OrderStatus.Shipped);
            order.TransitionTo(OrderStatus.Delivered);
        }
        else if (current == OrderStatus.Cancelled)
        {
            order.Cancel();
        }

        // Act & Assert
        Assert.Equal(expectedValid, order.CanTransitionTo(target));

        if (expectedValid)
        {
            order.TransitionTo(target);
            Assert.Equal(target, order.Status);
        }
        else
        {
            Assert.Throws<InvalidOrderStateTransitionException>(() => order.TransitionTo(target));
        }
    }

    [Fact]
    public async Task Api_InvalidStatusTransition_Returns422UnprocessableEntity()
    {
        // Arrange: Create a Pending order
        var client = _factory.CreateAuthenticatedClient(Roles.Admin);
        var orderId = await CreateTestOrderAsync();

        // Act: Attempt invalid transition directly from Pending to Delivered
        var updateRequest = new UpdateOrderStatusRequestDto("Delivered");
        var response = await client.PatchAsJsonAsync($"api/orders/{orderId}/status", updateRequest);

        // Assert
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        var errorContent = await response.Content.ReadAsStringAsync();
        Assert.Contains("INVALID_STATE_TRANSITION", errorContent);
    }

    [Fact]
    public async Task Api_ValidStatusTransitions_ProgressesThroughLifecycle()
    {
        // Arrange: Create a Pending order
        var client = _factory.CreateAuthenticatedClient(Roles.Admin);
        var orderId = await CreateTestOrderAsync();

        // 1. Pending -> Confirmed
        var confirmResp = await client.PatchAsJsonAsync($"api/orders/{orderId}/status", new UpdateOrderStatusRequestDto("Confirmed"));
        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);
        var confirmedDto = await confirmResp.Content.ReadFromJsonAsync<OrderResponseDto>();
        Assert.Equal("Confirmed", confirmedDto!.Status);

        // 2. Confirmed -> Shipped
        var shipResp = await client.PatchAsJsonAsync($"api/orders/{orderId}/status", new UpdateOrderStatusRequestDto("Shipped"));
        Assert.Equal(HttpStatusCode.OK, shipResp.StatusCode);
        var shippedDto = await shipResp.Content.ReadFromJsonAsync<OrderResponseDto>();
        Assert.Equal("Shipped", shippedDto!.Status);

        // 3. Shipped -> Delivered
        var deliverResp = await client.PatchAsJsonAsync($"api/orders/{orderId}/status", new UpdateOrderStatusRequestDto("Delivered"));
        Assert.Equal(HttpStatusCode.OK, deliverResp.StatusCode);
        var deliveredDto = await deliverResp.Content.ReadFromJsonAsync<OrderResponseDto>();
        Assert.Equal("Delivered", deliveredDto!.Status);

        // 4. Delivered is terminal -> attempt to cancel must fail with 422
        var cancelResp = await client.PostAsync($"api/orders/{orderId}/cancel", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cancelResp.StatusCode);
    }

    private async Task<Guid> CreateTestOrderAsync()
    {
        var testProductId = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OmsDbContext>();
            db.Products.Add(new Product(testProductId, "State Machine Test Product", "Desc", 45m, 100));
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient(Roles.Customer);
        var request = new CreateOrderRequestDto(
            CustomWebApplicationFactory.TestCustomerId,
            "State Machine Test Address",
            new List<CreateOrderItemDto> { new(testProductId, 1) });

        var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/orders")
        {
            Content = JsonContent.Create(request)
        };
        httpRequest.Headers.Add("Idempotency-Key", $"sm-test-{Guid.NewGuid():N}");

        var response = await client.SendAsync(httpRequest);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await response.Content.ReadFromJsonAsync<OrderResponseDto>();
        return order!.Id;
    }
}
