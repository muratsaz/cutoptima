import type { AuthResponse, ProblemDetails } from '../types/api';

const ACCESS_TOKEN_KEY = 'cutoptima_access_token';
const REFRESH_TOKEN_KEY = 'cutoptima_refresh_token';

export class ApiError extends Error {
  status: number;
  problem?: ProblemDetails;

  constructor(status: number, message: string, problem?: ProblemDetails) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
  }
}

export function getStoredAccessToken(): string | null {
  return sessionStorage.getItem(ACCESS_TOKEN_KEY);
}

export function getStoredRefreshToken(): string | null {
  return sessionStorage.getItem(REFRESH_TOKEN_KEY);
}

export function storeTokens(accessToken: string, refreshToken: string): void {
  sessionStorage.setItem(ACCESS_TOKEN_KEY, accessToken);
  sessionStorage.setItem(REFRESH_TOKEN_KEY, refreshToken);
}

export function clearTokens(): void {
  sessionStorage.removeItem(ACCESS_TOKEN_KEY);
  sessionStorage.removeItem(REFRESH_TOKEN_KEY);
}

// Single-flight refresh lock so concurrent 401 responses trigger AT MOST ONE /api/auth/refresh call
let inFlightRefresh: Promise<string | null> | null = null;
let onSessionExpiredCallback: (() => void) | null = null;

export function setOnSessionExpired(cb: (() => void) | null): void {
  onSessionExpiredCallback = cb;
}

async function performSingleFlightRefresh(): Promise<string | null> {
  if (inFlightRefresh) {
    return inFlightRefresh;
  }

  const refreshToken = getStoredRefreshToken();
  if (!refreshToken) {
    return null;
  }

  inFlightRefresh = (async () => {
    try {
      const resp = await fetch('/api/auth/refresh', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ refreshToken }),
      });

      if (!resp.ok) {
        clearTokens();
        onSessionExpiredCallback?.();
        return null;
      }

      const data = (await resp.json()) as AuthResponse;
      storeTokens(data.accessToken, data.refreshToken);
      return data.accessToken;
    } catch {
      clearTokens();
      onSessionExpiredCallback?.();
      return null;
    } finally {
      inFlightRefresh = null;
    }
  })();

  return inFlightRefresh;
}

export function formatApiError(err: unknown): string {
  if (err instanceof ApiError) {
    if (err.status === 401) {
      return err.problem?.detail || 'Oturum doğrulanamadı veya süresi doldu. Lütfen tekrar giriş yapın.';
    }
    if (err.status === 403) {
      return 'Bu işlem için yetkiniz bulunmuyor (403 Forbidden).';
    }
    if (err.problem?.errors) {
      const fieldMsgs = Object.entries(err.problem.errors)
        .map(([field, msgs]) => `${field}: ${msgs.join(', ')}`)
        .join(' | ');
      return `${err.problem.title || 'Doğrulama Hatası'}: ${fieldMsgs}`;
    }
    if (err.problem?.detail) {
      return err.problem.detail;
    }
    return err.message;
  }
  if (err instanceof Error) return err.message;
  return 'Beklenmeyen bir hata oluştu.';
}

async function parseErrorResponse(resp: Response): Promise<ApiError> {
  let problem: ProblemDetails | undefined;
  let message = `HTTP ${resp.status}`;

  try {
    const text = await resp.text();
    if (text) {
      const parsed = JSON.parse(text) as ProblemDetails;
      problem = parsed;
      message = parsed.detail || parsed.title || message;
    }
  } catch {
    // Non-JSON error body
  }

  return new ApiError(resp.status, message, problem);
}

export async function apiRequest<T>(
  path: string,
  options: RequestInit = {},
  { skipAuth = false }: { skipAuth?: boolean } = {}
): Promise<T> {
  const buildHeaders = (token: string | null): Headers => {
    const h = new Headers(options.headers);
    if (!h.has('Content-Type') && options.body && typeof options.body === 'string') {
      h.set('Content-Type', 'application/json');
    }
    if (!skipAuth && token) {
      h.set('Authorization', `Bearer ${token}`);
    }
    return h;
  };

  let token = skipAuth ? null : getStoredAccessToken();
  let resp = await fetch(path, { ...options, headers: buildHeaders(token) });

  // Handle 401 with single-flight token refresh (skip for login/refresh calls)
  if (resp.status === 401 && !skipAuth && getStoredRefreshToken()) {
    const newToken = await performSingleFlightRefresh();
    if (newToken) {
      token = newToken;
      resp = await fetch(path, { ...options, headers: buildHeaders(token) });
    }
  }

  if (!resp.ok) {
    throw await parseErrorResponse(resp);
  }

  if (resp.status === 204) {
    return undefined as T;
  }

  return (await resp.json()) as T;
}

export async function apiDownloadBlob(path: string, fallbackFileName: string): Promise<void> {
  const buildHeaders = (token: string | null): Headers => {
    const h = new Headers();
    if (token) h.set('Authorization', `Bearer ${token}`);
    return h;
  };

  let token = getStoredAccessToken();
  let resp = await fetch(path, { method: 'GET', headers: buildHeaders(token) });

  if (resp.status === 401 && getStoredRefreshToken()) {
    const newToken = await performSingleFlightRefresh();
    if (newToken) {
      token = newToken;
      resp = await fetch(path, { method: 'GET', headers: buildHeaders(token) });
    }
  }

  if (!resp.ok) {
    throw await parseErrorResponse(resp);
  }

  const blob = await resp.blob();
  const disposition = resp.headers.get('Content-Disposition');
  let fileName = fallbackFileName;
  if (disposition) {
    const match = /filename\*?=(?:UTF-8''|")?([^";]+)/i.exec(disposition);
    if (match?.[1]) fileName = decodeURIComponent(match[1].replace(/"/g, '').trim());
  }

  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
}
