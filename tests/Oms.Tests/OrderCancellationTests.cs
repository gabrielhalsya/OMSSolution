using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Oms.Application.DTOs.Orders;
using Oms.Domain.Entities;
using Oms.Infrastructure.Persistence;

namespace Oms.Tests;

public class OrderCancellationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public OrderCancellationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CancelOrder_RestoresInventoryStock_AndRejectsDoubleCancellation()
    {
        // Arrange: create test product with stock = 20
        var testProductId = Guid.NewGuid();
        const int initialStock = 20;
        const int orderQuantity = 6;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OmsDbContext>();
            db.Products.Add(new Product(testProductId, "Cancellation Test Product", "Desc", 60m, initialStock));
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient(Roles.Customer);
        var request = new CreateOrderRequestDto(
            CustomWebApplicationFactory.TestCustomerId,
            "789 Refund Avenue",
            new List<CreateOrderItemDto> { new(testProductId, orderQuantity) });

        var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/orders")
        {
            Content = JsonContent.Create(request)
        };
        httpRequest.Headers.Add("Idempotency-Key", $"cancel-test-{Guid.NewGuid():N}");

        var createResponse = await client.SendAsync(httpRequest);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var order = await createResponse.Content.ReadFromJsonAsync<OrderResponseDto>();
        Assert.NotNull(order);

        // Verify stock dropped to 14 (20 - 6)
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OmsDbContext>();
            var product = await db.Products.FindAsync(testProductId);
            Assert.Equal(14, product!.StockQuantity);
        }

        // Act 1: Cancel the order
        var cancelResponse = await client.PostAsync($"api/orders/{order.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResponse.StatusCode);
        var cancelledOrder = await cancelResponse.Content.ReadFromJsonAsync<OrderResponseDto>();
        Assert.Equal("Cancelled", cancelledOrder!.Status);

        // Assert 1: Inventory stock was restored to 20
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OmsDbContext>();
            var product = await db.Products.FindAsync(testProductId);
            Assert.Equal(20, product!.StockQuantity);
        }

        // Act 2: Attempt second cancellation (Mitigation for Double Inventory Refund Race Condition)
        var secondCancelResponse = await client.PostAsync($"api/orders/{order.Id}/cancel", null);

        // Assert 2: Must be rejected with 422 Unprocessable Entity
        Assert.Equal(HttpStatusCode.UnprocessableEntity, secondCancelResponse.StatusCode);

        // Assert 3: Stock MUST remain at 20 (not double-refunded to 26!)
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OmsDbContext>();
            var product = await db.Products.FindAsync(testProductId);
            Assert.Equal(20, product!.StockQuantity);
        }
    }
}
