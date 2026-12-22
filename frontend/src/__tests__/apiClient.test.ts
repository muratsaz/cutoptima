import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  ApiError,
  apiRequest,
  clearTokens,
  formatApiError,
  getStoredAccessToken,
  storeTokens,
} from '../lib/apiClient';

describe('apiClient single-flight 401 refresh and ProblemDetails', () => {
  beforeEach(() => {
    clearTokens();
    vi.restoreAllMocks();
  });

  afterEach(() => {
    clearTokens();
  });

  it('deduplicates concurrent 401 responses into a single /api/auth/refresh call', async () => {
    storeTokens('expired-access', 'initial-refresh');

    let refreshCalls = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/refresh') {
        refreshCalls += 1;
        await new Promise((r) => setTimeout(r, 25));
        return new Response(
          JSON.stringify({
            accessToken: 'fresh-access',
            accessTokenExpiresAtUtc: new Date(Date.now() + 600_000).toISOString(),
            refreshToken: 'rotated-refresh',
            refreshTokenExpiresAtUtc: new Date(Date.now() + 86400_000).toISOString(),
            user: { id: 'u1', username: 'planner', email: 'p@c.local', fullName: 'Planner', role: 'Planner' },
          }),
          { status: 200, headers: { 'Content-Type': 'application/json' } }
        );
      }

      const authHeader = new Headers(init?.headers).get('Authorization');
      if (authHeader === 'Bearer expired-access') {
        return new Response(JSON.stringify({ status: 401, detail: 'Token expired' }), { status: 401 });
      }
      if (authHeader === 'Bearer fresh-access') {
        return new Response(JSON.stringify({ ok: true, path: url }), { status: 200 });
      }
      return new Response(null, { status: 401 });
    });

    vi.stubGlobal('fetch', fetchMock);

    const [r1, r2, r3] = await Promise.all([
      apiRequest<{ ok: boolean }>('/api/stocks'),
      apiRequest<{ ok: boolean }>('/api/orders'),
      apiRequest<{ ok: boolean }>('/api/cutting-jobs'),
    ]);

    expect(refreshCalls).toBe(1);
    expect(r1.ok).toBe(true);
    expect(r2.ok).toBe(true);
    expect(r3.ok).toBe(true);
    expect(getStoredAccessToken()).toBe('fresh-access');
  });

  it('formats 403 and ValidationProblemDetails clearly', () => {
    expect(formatApiError(new ApiError(403, 'Forbidden'))).toContain('403');
    const vpd = new ApiError(400, 'Validation Failed', {
      status: 400,
      title: 'Validation Failed',
      errors: { RollLengthM: ['RollLengthM is required'] },
    });
    expect(formatApiError(vpd)).toContain('RollLengthM');
  });
});
