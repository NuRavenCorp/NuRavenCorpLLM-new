const API_PATH_PREFIXES = ["/api", "/hubs", "/agent", "/v1"];

function isApiRequest(pathname: string): boolean {
    return API_PATH_PREFIXES.some((prefix) => pathname === prefix || pathname.startsWith(`${prefix}/`));
}

function normalizeOrigin(origin: string): string {
    return origin.endsWith("/") ? origin.slice(0, -1) : origin;
}

export default {
    async fetch(request: Request, env: { ASSETS: Fetcher; API_ORIGIN?: string }): Promise<Response> {
        const url = new URL(request.url);

        if (isApiRequest(url.pathname)) {
            if (!env.API_ORIGIN) {
                return new Response("Cloudflare worker is missing API_ORIGIN.", { status: 500 });
            }

            const upstream = `${normalizeOrigin(env.API_ORIGIN)}${url.pathname}${url.search}`;
            return fetch(new Request(upstream, request));
        }

        return env.ASSETS.fetch(request);
    }
};
