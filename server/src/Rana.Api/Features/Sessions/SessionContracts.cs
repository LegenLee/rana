using Rana.Core.Entities;

namespace Rana.Api.Features.Sessions;

public sealed record SessionResponse(
    Guid Id,
    ClientKind Client,
    string? ClientName,
    string? UserAgent,
    DateTime CreatedAt,
    DateTime LastSeenAt,
    DateTime ExpiresAt,
    bool Current);
