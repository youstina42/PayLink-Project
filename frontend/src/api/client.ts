import axios from 'axios';

export const API_BASE_URL =
  (import.meta.env.VITE_API_BASE_URL as string | undefined)?.replace(/\/+$/, '') ||
  'http://localhost:8080';

export const TOKEN_STORAGE_KEY = 'paylink_access_token';

export const apiClient = axios.create({
  baseURL: API_BASE_URL,
  headers: {
    Accept: 'application/json',
  },
  timeout: 30000,
});

apiClient.interceptors.request.use((config) => {
  const token = localStorage.getItem(TOKEN_STORAGE_KEY);
  if (token) {
    config.headers.Authorization = `Bearer ${token}`;
  }
  return config;
});

let unauthorizedHandler: (() => void) | null = null;

export function registerUnauthorizedHandler(handler: (() => void) | null): void {
  unauthorizedHandler = handler;
}

apiClient.interceptors.response.use(
  (response) => response,
  (error: unknown) => {
    if (axios.isAxiosError(error) && error.response?.status === 401) {
      const requestUrl = error.config?.url ?? '';
      if (!requestUrl.includes('/api/auth/token') && unauthorizedHandler) {
        unauthorizedHandler();
      }
    }
    return Promise.reject(error);
  },
);

export function extractApiError(error: unknown): string {
  if (axios.isAxiosError(error)) {
    const status = error.response?.status;
    const data = error.response?.data as Record<string, unknown> | string | undefined;

    if (!error.response) {
      return `Unable to reach backend at ${API_BASE_URL}. Ensure the PayLink API is running.`;
    }

    if (typeof data === 'string' && data.trim().length > 0) {
      return `[HTTP ${status}] ${data}`;
    }

    if (data && typeof data === 'object') {
      // RFC 7807 ValidationProblemDetails: { title, detail, errors: { field: [msgs] } }
      if (data.errors && typeof data.errors === 'object' && !Array.isArray(data.errors)) {
        const fieldErrors = Object.entries(data.errors as Record<string, unknown>)
          .map(([field, msgs]) => {
            const list = Array.isArray(msgs) ? msgs.join(', ') : String(msgs);
            return field ? `${field}: ${list}` : list;
          })
          .join(' | ');
        if (fieldErrors) {
          return `[HTTP ${status}] ${fieldErrors}`;
        }
      }

      // BillerCatalog validate-input: { valid: false, errors: string[] }
      if (Array.isArray(data.errors) && data.errors.length > 0) {
        return `[HTTP ${status}] ${data.errors.map(String).join(' | ')}`;
      }

      if (typeof data.detail === 'string' && data.detail.trim().length > 0) {
        const title = typeof data.title === 'string' ? `${data.title}: ` : '';
        return `[HTTP ${status}] ${title}${data.detail}`;
      }

      if (typeof data.message === 'string' && data.message.trim().length > 0) {
        return `[HTTP ${status}] ${data.message}`;
      }

      if (typeof data.error === 'string' && data.error.trim().length > 0) {
        return `[HTTP ${status}] ${data.error}`;
      }

      if (typeof data.title === 'string' && data.title.trim().length > 0) {
        return `[HTTP ${status}] ${data.title}`;
      }
    }

    return `Request failed with HTTP ${status ?? 'unknown'}.`;
  }

  if (error instanceof Error) {
    return error.message;
  }

  return 'An unexpected error occurred.';
}

export function generateUuid(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  // Fallback RFC 4122 v4 UUID
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (ch) => {
    const r = (Math.random() * 16) | 0;
    const v = ch === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

export function formatMoney(amount: number | null | undefined, currency = 'EGP'): string {
  if (amount === null || amount === undefined || Number.isNaN(amount)) {
    return '-';
  }
  return `${amount.toFixed(2)} ${currency}`;
}

export function formatUtc(iso: string | null | undefined): string {
  if (!iso) {
    return '-';
  }
  const date = new Date(iso);
  if (Number.isNaN(date.getTime())) {
    return iso;
  }
  return date.toLocaleString();
}
