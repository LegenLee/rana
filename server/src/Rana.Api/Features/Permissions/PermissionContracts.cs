using Rana.Core.Permissions;

namespace Rana.Api.Features.Permissions;

/// <summary>동작 하나. Name은 요청의 언어로 만든 화면 이름이다 (locales의 actions.{키}).</summary>
public sealed record ActionResponse(string Key, ActionScope Scope, string Name);

public sealed record ActionListResponse(IReadOnlyList<ActionResponse> Actions);

/// <summary>내 시스템 권한. 관리자는 모든 시스템 동작을 가진다. 프로젝트 동작은 프로젝트마다 다르므로 담지 않는다.</summary>
public sealed record MyPermissionsResponse(bool IsAdmin, IReadOnlyList<string> Actions);
