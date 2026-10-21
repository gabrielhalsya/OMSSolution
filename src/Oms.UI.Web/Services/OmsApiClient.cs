using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Oms.Application.Common;
using Oms.Application.DTOs.Auth;
using Oms.Application.DTOs.Orders;
using Oms.Application.DTOs.Products;

namespace Oms.UI.Web.Services;

public class ApiException : Exception
{
    public int StatusCode { get; }
    public ProblemDetails? Problem { get; }

    public ApiException(int statusCode, string message, ProblemDetails? problem = null) : base(message)
    {
        StatusCode = statusCode;
        Problem = problem;
    }
}

public class OmsApiClient
{
    private readonly HttpClient _http;
    private readonly CustomAuthStateProvider _authState;

    public OmsApiClient(HttpClient http, CustomAuthStateProvider authState)
    {
        _http = http;
        _authState = authState;
    }

    private void EnsureAuthHeader()
    {
        var token = _authState.CurrentToken;
        if (!string.IsNullOrEmpty(token))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        else
        {
            _http.DefaultRequestHeaders.Authorization = null;
        }
    }

    public async Task<AuthResponseDto> LoginAsync(LoginRequestDto request)
    {
        var response = await _http.PostAsJsonAsync("api/auth/login", request);
        await EnsureSuccessAsync(response);

        var auth = await response.Content.ReadFromJsonAsync<AuthResponseDto>()
            ?? throw new ApiException(500, "Invalid auth response payload.");

        _authState.MarkUserAsAuthenticated(auth);
        return auth;
    }

    public async Task<AuthResponseDto> RegisterAsync(RegisterRequestDto request)
    {
        var response = await _http.PostAsJsonAsync("api/auth/register", request);
        await EnsureSuccessAsync(response);

        var auth = await response.Content.ReadFromJsonAsync<AuthResponseDto>()
            ?? throw new ApiException(500, "Invalid register response payload.");

        _authState.MarkUserAsAuthenticated(auth);
        return auth;
    }

    public void Logout()
    {
        _authState.MarkUserAsLoggedOut();
        _http.DefaultRequestHeaders.Authorization = null;
    }

    public async Task<IReadOnlyList<ProductResponseDto>> GetProductsAsync()
    {
        var response = await _http.GetAsync("api/products");
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<List<ProductResponseDto>>()
            ?? new List<ProductResponseDto>();
    }

    public async Task<ProductResponseDto> GetProductByIdAsync(Guid id)
    {
        var response = await _http.GetAsync($"api/products/{id}");
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<ProductResponseDto>()
            ?? throw new ApiException(404, "Product not found.");
    }

    public async Task<ProductResponseDto> UpdateProductStockAsync(Guid id, int newStock)
    {
        EnsureAuthHeader();
        var response = await _http.PutAsJsonAsync($"api/products/{id}/stock", new UpdateStockRequestDto(newStock));
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<ProductResponseDto>()
            ?? throw new ApiException(500, "Invalid response updating stock.");
    }

    public async Task<OrderResponseDto> CreateOrderAsync(CreateOrderRequestDto request, string? idempotencyKey = null)
    {
        EnsureAuthHeader();

        // Automatic generation of Idempotency-Key if not supplied
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey;

        var requestMessage = new HttpRequestMessage(HttpMethod.Post, "api/orders")
        {
            Content = JsonContent.Create(request)
        };
        requestMessage.Headers.Add("Idempotency-Key", key);

        var response = await _http.SendAsync(requestMessage);
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<OrderResponseDto>()
            ?? throw new ApiException(500, "Invalid order creation response.");
    }

    public async Task<OrderResponseDto> GetOrderByIdAsync(Guid id)
    {
        EnsureAuthHeader();
        var response = await _http.GetAsync($"api/orders/{id}");
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<OrderResponseDto>()
            ?? throw new ApiException(404, "Order not found.");
    }

    public async Task<PagedResult<OrderResponseDto>> ListOrdersAsync(OrderFilterDto filter)
    {
        EnsureAuthHeader();

        var queryParams = new List<string>
        {
            $"pageNumber={filter.PageNumber}",
            $"pageSize={filter.PageSize}"
        };

        if (!string.IsNullOrWhiteSpace(filter.Status))
            queryParams.Add($"status={Uri.EscapeDataString(filter.Status)}");
        if (filter.CustomerId.HasValue && filter.CustomerId.Value != Guid.Empty)
            queryParams.Add($"customerId={filter.CustomerId.Value}");
        if (filter.StartDate.HasValue)
            queryParams.Add($"startDate={Uri.EscapeDataString(filter.StartDate.Value.ToString("o"))}");
        if (filter.EndDate.HasValue)
            queryParams.Add($"endDate={Uri.EscapeDataString(filter.EndDate.Value.ToString("o"))}");

        var url = $"api/orders?{string.Join("&", queryParams)}";
        var response = await _http.GetAsync(url);
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<PagedResult<OrderResponseDto>>()
            ?? new PagedResult<OrderResponseDto>();
    }

    public async Task<OrderResponseDto> UpdateOrderStatusAsync(Guid orderId, string newStatus)
    {
        EnsureAuthHeader();
        var response = await _http.PatchAsJsonAsync($"api/orders/{orderId}/status", new UpdateOrderStatusRequestDto(newStatus));
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<OrderResponseDto>()
            ?? throw new ApiException(500, "Invalid response updating order status.");
    }

    public async Task<OrderResponseDto> CancelOrderAsync(Guid orderId)
    {
        EnsureAuthHeader();
        var response = await _http.PostAsync($"api/orders/{orderId}/cancel", null);
        await EnsureSuccessAsync(response);

        return await response.Content.ReadFromJsonAsync<OrderResponseDto>()
            ?? throw new ApiException(500, "Invalid response cancelling order.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        var statusCode = (int)response.StatusCode;
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            var message = problem?.Detail ?? problem?.Title ?? $"API request failed with status code {statusCode}.";
            throw new ApiException(statusCode, message, problem);
        }
        catch (JsonException)
        {
            var raw = await response.Content.ReadAsStringAsync();
            throw new ApiException(statusCode, !string.IsNullOrWhiteSpace(raw) ? raw : $"API request failed ({statusCode}).");
        }
    }
}
