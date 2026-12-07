/** GET /api/info 응답. 서버의 ServerInfo와 같은 모양이다. */
export interface ServerInfo {
  serverVersion: string;
  apiVersions: string[];
  minClientVersions: Record<string, string>;
  features: string[];
}

export interface ClientOptions {
  /** 서버 주소. 비우면 현재 페이지와 같은 출처로 요청한다 (웹). */
  baseUrl?: string;
  fetch?: typeof globalThis.fetch;
}

export async function getServerInfo(options: ClientOptions = {}): Promise<ServerInfo> {
  const fetchFn = options.fetch ?? globalThis.fetch;
  const response = await fetchFn(`${options.baseUrl ?? ''}/api/info`, {
    headers: { Accept: 'application/json' },
  });
  if (!response.ok) {
    throw new Error(`GET /api/info failed: ${response.status}`);
  }
  return (await response.json()) as ServerInfo;
}
