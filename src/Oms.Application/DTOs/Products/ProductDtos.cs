namespace Oms.Application.DTOs.Products;

public record ProductResponseDto(
    Guid Id,
    string Name,
    string Description,
    decimal Price,
    int StockQuantity,
    uint Version);

public record CreateProductRequestDto(
    string Name,
    string Description,
    decimal Price,
    int InitialStock);

public record UpdateStockRequestDto(
    int NewStockQuantity);
