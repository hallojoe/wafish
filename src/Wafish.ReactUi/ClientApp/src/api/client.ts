export type JsonObject = Record<string, unknown>;
export interface AppConfig {
  protocol?: number;
  standalone?: boolean;
  identity?: string;
  role?: string;
  uiBase: string;
  apiBase: string;
  authMode: string;
  apiKeyHeader: string;
  locale: string;
  ai: boolean;
  mcp: boolean;
  webAuthn?: boolean;
  visitorProviders?: boolean;
  nativeIngress?: boolean;
  mediaSources?: boolean;
  messaging?: boolean;
  controller?: boolean;
}
export const config: AppConfig = JSON.parse(
  document.getElementById("app-config")?.textContent ??
    JSON.stringify({
      uiBase: "",
      apiBase: "/wafish",
      authMode: import.meta.env.VITE_AUTH_MODE ?? "DefaultJwt",
      apiKeyHeader: "X-Api-Key",
      locale: "en-US",
      ai: true,
      mcp: false,
    }),
);
export const requestCredentials = (): RequestCredentials =>
  ["BasicAuth", "ApiKey"].includes(config.authMode) ? "omit" : "same-origin";
let credential: Record<string, string> = {};
let onUnauthorized = () => {};
export const setCredential = (value: Record<string, string>) => {
  credential = value;
};
export const authHeaders = () => ({
  ...credential,
  "X-Gateway-Locale": "en-US",
});
export const onSessionExpired = (callback: () => void) => {
  onUnauthorized = callback;
};
export const object = (value: unknown): JsonObject =>
  value !== null && typeof value === "object" && !Array.isArray(value)
    ? (value as JsonObject)
    : {};
export function field(value: unknown, name: string): unknown {
  const obj = object(value);
  return obj[
    Object.keys(obj).find((k) => k.toLowerCase() === name.toLowerCase()) ?? name
  ];
}
export function text(value: unknown, fallback = "—"): string {
  return value == null
    ? fallback
    : typeof value === "object"
      ? JSON.stringify(value)
      : String(value);
}
export function rows(value: unknown): JsonObject[] {
  const list = Array.isArray(value)
    ? value
    : (field(value, "items") ??
      field(value, "records") ??
      field(value, "logs") ??
      field(value, "entries") ??
      []);
  return Array.isArray(list) ? list.map(object) : [];
}
export function setField(value: JsonObject, name: string, data: unknown) {
  const key =
    Object.keys(value).find((k) => k.toLowerCase() === name.toLowerCase()) ??
    name;
  return { ...value, [key]: data };
}
export class ApiError extends Error {
  status: number;
  result: JsonObject;
  constructor(status: number, result: JsonObject) {
    super(
      text(
        field(result, "message") ?? field(result, "title"),
        `HTTP ${status}`,
      ),
    );
    this.status = status;
    this.result = result;
  }
}
export async function api<T = unknown>(
  path: string,
  init: RequestInit = {},
  expireSessionOnUnauthorized = true,
): Promise<T> {
  const response = await fetch(config.apiBase + "/" + path.replace(/^\//, ""), {
    ...init,
    credentials: requestCredentials(),
    headers: {
      ...authHeaders(),
      ...(init.body ? { "Content-Type": "application/json" } : {}),
      ...init.headers,
    },
  });
  const data: unknown =
    response.status === 204
      ? {}
      : await response.json().catch(() => ({ message: response.statusText }));
  const code = Number(field(data, "code") ?? response.status);
  if (
    !response.ok ||
    code >= 400 ||
    field(data, "success") === false ||
    field(field(data, "data"), "success") === false ||
    field(data, "ok") === false ||
    Number(field(field(data, "data"), "failed") ?? 0) > 0
  ) {
    if (
      expireSessionOnUnauthorized &&
      response.status === 401 &&
      !path.includes("login")
    )
      onUnauthorized();
    throw new ApiError(
      response.status >= 400 ? response.status : code >= 400 ? code : 400,
      { ...object(data), ...object(field(data, "data")) },
    );
  }
  return (field(data, "data") ?? data) as T;
}
export const write = <T = unknown>(
  path: string,
  method: string,
  body?: unknown,
) =>
  api<T>(path, {
    method,
    ...(body === undefined ? {} : { body: JSON.stringify(body) }),
  });
export async function download(path: string, filename: string) {
  const response = await fetch(config.apiBase + "/" + path, {
    credentials: requestCredentials(),
    headers: authHeaders(),
  });
  if (!response.ok)
    throw new ApiError(response.status, { message: response.statusText });
  saveBlob(await response.blob(), filename);
}
export function saveBlob(blob: Blob, filename: string) {
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = filename;
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
export const idPath = (id: string) => encodeURIComponent(id);

export async function loadConsoleBootstrap() {
  const login = await api<Pick<AppConfig, "protocol" | "authMode" | "apiKeyHeader" | "webAuthn" | "locale">>(
    "api/console/v1/bootstrap",
  ).catch(error => {
    if (error instanceof ApiError && error.status === 404)
      throw new Error("This target does not support console protocol 1. Check its version and administration prefix.");
    throw error;
  });
  if (login.protocol !== 1 || typeof login.authMode !== "string")
    throw new Error("This target does not support console protocol 1.");
  config.protocol = login.protocol;
  config.authMode = login.authMode;
  config.apiKeyHeader = login.apiKeyHeader;
  config.webAuthn = login.webAuthn;
  config.locale = login.locale;
}

export async function loadConsoleCapabilities(signal?: AbortSignal) {
  const result = await api<AppConfig>("api/console/v1/capabilities", { signal });
  if (result.protocol !== 1 || typeof result.identity !== "string")
    throw new Error("This target does not support console protocol 1.");
  config.identity = result.identity;
  config.role = result.role;
  config.controller = result.controller;
  config.mediaSources = result.mediaSources;
  config.messaging = result.messaging;
  config.visitorProviders = result.visitorProviders;
  config.nativeIngress = result.nativeIngress;
  config.ai = result.ai;
  config.mcp = result.mcp;
}


export function targetLabel() {
  return config.standalone
    ? [config.identity, window.location.host].filter(Boolean).join(" · ")
    : config.identity ?? "Wafish";
}
