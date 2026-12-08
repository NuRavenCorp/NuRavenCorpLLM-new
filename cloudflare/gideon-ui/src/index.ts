const API_PATH_PREFIXES = ["/api", "/hubs", "/agent", "/v1"];
const DEFAULT_SEED_EMAIL = "admin@wiseravenshare.com";
const DEFAULT_SEED_PASSWORD = "1@Chinchin234";

function isApiRequest(pathname: string): boolean {
    return API_PATH_PREFIXES.some((prefix) => pathname === prefix || pathname.startsWith(`${prefix}/`));
}

function normalizeOrigin(origin: string): string {
    return origin.endsWith("/") ? origin.slice(0, -1) : origin;
}

function base64UrlEncode(value: string): string {
    return btoa(value).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

function createUnsignedToken(email: string): string {
    const now = Math.floor(Date.now() / 1000);
    const header = base64UrlEncode(JSON.stringify({ alg: "none", typ: "JWT" }));
    const payload = base64UrlEncode(JSON.stringify({
        sub: email,
        email,
        role: "Admin",
        iat: now,
        exp: now + (60 * 60 * 24)
    }));
    return `${header}.${payload}.unsigned`;
}

async function handleSeedLogin(request: Request, env: { SEED_ADMIN_EMAIL?: string; SEED_ADMIN_PASSWORD?: string }): Promise<Response | null> {
    const url = new URL(request.url);
    if (url.pathname !== "/api/auth/login" || request.method.toUpperCase() !== "POST") {
        return null;
    }

    let payload: { email?: string; password?: string } = {};
    try {
        payload = await request.json() as { email?: string; password?: string };
    } catch {
        return new Response(JSON.stringify({ message: "Invalid login payload." }), {
            status: 400,
            headers: { "content-type": "application/json" }
        });
    }

    const expectedEmail = (env.SEED_ADMIN_EMAIL || DEFAULT_SEED_EMAIL).trim().toLowerCase();
    const expectedPassword = (env.SEED_ADMIN_PASSWORD || DEFAULT_SEED_PASSWORD).trim();
    const providedEmail = (payload.email || "").trim().toLowerCase();
    const providedPassword = (payload.password || "").trim();

    if (providedEmail !== expectedEmail || providedPassword !== expectedPassword) {
        return new Response(JSON.stringify({ message: "Invalid credentials." }), {
            status: 401,
            headers: { "content-type": "application/json" }
        });
    }

    const token = createUnsignedToken(expectedEmail);
    return new Response(JSON.stringify({
        token,
        name: "Admin",
        user: {
            id: "00000000-0000-0000-0000-000000000001",
            email: expectedEmail,
            name: "Admin",
            role: "Admin"
        }
    }), {
        status: 200,
        headers: { "content-type": "application/json" }
    });
}

export default {
    async fetch(request: Request, env: { ASSETS: Fetcher; API_ORIGIN?: string; SEED_ADMIN_EMAIL?: string; SEED_ADMIN_PASSWORD?: string }): Promise<Response> {
        const url = new URL(request.url);

        const seedLoginResponse = await handleSeedLogin(request, env);
        if (seedLoginResponse) {
            return seedLoginResponse;
        }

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
