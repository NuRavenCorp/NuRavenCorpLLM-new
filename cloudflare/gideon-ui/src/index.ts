const API_PATH_PREFIXES = ["/api", "/assistant", "/hubs", "/agent", "/v1"];
const LEGACY_AI_COMMAND_PATH = "/ai";
const AI_COMMAND_UPSTREAM_PATH = "/api/ai/command";

function isApiRequest(pathname: string): boolean {
    return API_PATH_PREFIXES.some((prefix) => pathname === prefix || pathname.startsWith(`${prefix}/`));
}

function isLegacyAiCommandRequest(pathname: string, method: string): boolean {
    return pathname === LEGACY_AI_COMMAND_PATH && method.toUpperCase() === "POST";
}

function isPreflightRequest(method: string): boolean {
    return method.toUpperCase() === "OPTIONS";
}

function resolveUpstreamPath(pathname: string, method: string): string {
    if (isLegacyAiCommandRequest(pathname, method)) {
        return AI_COMMAND_UPSTREAM_PATH;
    }

    return pathname;
}

function normalizeOrigin(origin: string): string {
    return origin.endsWith("/") ? origin.slice(0, -1) : origin;
}

export default {
    async fetch(request: Request, env: { ASSETS: Fetcher; API_ORIGIN?: string }): Promise<Response> {
        const url = new URL(request.url);

        if (isApiRequest(url.pathname) || isLegacyAiCommandRequest(url.pathname, request.method)) {
            if (!env.API_ORIGIN) {
                return new Response("Cloudflare worker is missing API_ORIGIN.", { status: 500 });
            }

            const upstreamPath = resolveUpstreamPath(url.pathname, request.method);
            const upstream = `${normalizeOrigin(env.API_ORIGIN)}${upstreamPath}${url.search}`;
            return fetch(new Request(upstream, request));
        }

        if (isPreflightRequest(request.method)) {
            return new Response(null, {
                status: 204,
                headers: {
                    "Access-Control-Allow-Origin": "*",
                    "Access-Control-Allow-Methods": "GET,HEAD,POST,PUT,PATCH,DELETE,OPTIONS",
                    "Access-Control-Allow-Headers": request.headers.get("Access-Control-Request-Headers") ?? "*",
                    "Access-Control-Max-Age": "86400"
                }
            });
        }

        return env.ASSETS.fetch(request);
    }
};
