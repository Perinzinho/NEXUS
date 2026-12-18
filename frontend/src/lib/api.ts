// Cliente HTTP do dashboard NEXUS.
// - Em desenvolvimento o Vite faz proxy de /api para http://localhost:5080.
// - Em produção (container nginx) /api também é proxy reverso para o backend.
// - É possível apontar direto para outra URL com VITE_API_BASE_URL (ex.: http://localhost:5080/api).
export const API_BASE = ((import.meta.env.VITE_API_BASE_URL as string | undefined) || '/api').replace(/\/+$/, '');

const TOKEN_KEY = 'nexus_token';

export const tokenStore = {
  get(): string | null {
    try { return localStorage.getItem(TOKEN_KEY); } catch { return null; }
  },
  set(token: string) {
    try { localStorage.setItem(TOKEN_KEY, token); } catch { /* armazenamento indisponível */ }
  },
  clear() {
    try { localStorage.removeItem(TOKEN_KEY); } catch { /* ignore */ }
  },
};

export class ApiError extends Error {
  status: number;
  title: string;
  detail: string;
  errors?: Record<string, string[]>;
  retryable?: boolean;
  payload?: any;

  constructor(status: number, title: string, detail: string, payload?: any) {
    super(detail || title || `Erro ${status}`);
    this.name = 'ApiError';
    this.status = status;
    this.title = title;
    this.detail = detail;
    this.errors = payload?.errors;
    this.retryable = payload?.retryable;
    this.payload = payload;
  }
}

export function toQuery(params: Record<string, unknown>): string {
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v === undefined || v === null || v === '') continue;
    if (Array.isArray(v)) v.forEach((item) => { if (item !== undefined && item !== null && item !== '') sp.append(k, String(item)); });
    else sp.append(k, String(v));
  }
  const s = sp.toString();
  return s ? `?${s}` : '';
}

type ApiOptions = {
  method?: string;
  body?: unknown;
  signal?: AbortSignal;
  auth?: boolean;
};

export async function api<T = any>(path: string, options: ApiOptions = {}): Promise<T> {
  const { method = 'GET', body, signal, auth = true } = options;
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (auth) {
    const token = tokenStore.get();
    if (token) headers.Authorization = `Bearer ${token}`;
  }
  let payload: BodyInit | undefined;
  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
    payload = JSON.stringify(body);
  }
  let res: Response;
  try {
    res = await fetch(`${API_BASE}${path}`, { method, headers, body: payload, signal });
  } catch (err: any) {
    if (err?.name === 'AbortError') throw err;
    throw new ApiError(0, 'Sem conexão com a API', 'Não foi possível falar com o servidor do NEXUS. Verifique se o backend está em execução e se a URL da API está correta.');
  }
  const text = await res.text();
  let data: any = undefined;
  if (text) {
    try { data = JSON.parse(text); } catch { data = text; }
  }
  if (!res.ok) {
    if (res.status === 401 && auth) {
      tokenStore.clear();
      window.dispatchEvent(new Event('nexus:unauthorized'));
    }
    const problem = typeof data === 'object' && data ? data : {};
    let detail = problem.detail || problem.message || problem.title || (typeof data === 'string' && data.length < 400 ? data : '') || `A requisição falhou (HTTP ${res.status}).`;
    // Erros de validação do ASP.NET (ProblemDetails.errors) trazem o campo; priorizamos a mensagem em português.
    if (problem.errors && typeof problem.errors === 'object') {
      const msgs = Object.values(problem.errors as Record<string, string[]>).flat().filter(Boolean);
      if (msgs.length > 0) detail = msgs[0];
    }
    if (res.status === 429 && !problem.detail) detail = 'Limite de requisições atingido pela API externa. Aguarde alguns instantes e tente novamente.';
    throw new ApiError(res.status, problem.title || `Erro ${res.status}`, detail, data);
  }
  return data as T;
}

export function errorMessage(err: unknown): string {
  if (err instanceof ApiError) return err.detail || err.message;
  if (err instanceof Error) return err.message;
  return 'Erro inesperado.';
}

/** URL absoluta de um recurso da API (ex.: /api/videos/{id}/stream). */
export function apiUrl(path: string): string {
  if (/^https?:\/\//i.test(path)) return path;
  // API_BASE normalmente é "/api" (mesma origem). Se for absoluto, usamos a origem do backend.
  if (/^https?:\/\//i.test(API_BASE)) {
    const origin = API_BASE.replace(/\/api$/, '');
    return path.startsWith('/api') ? `${origin}${path}` : `${API_BASE}${path}`;
  }
  return path;
}

export type Paged<T> = { items: T[]; total: number; page: number; pageSize: number; totalPages: number };
