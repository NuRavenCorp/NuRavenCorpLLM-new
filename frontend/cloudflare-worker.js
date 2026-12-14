const DEXTER_HOSTS = new Set(["wise-ravens.online", "www.wise-ravens.online"]);

function normalizePrefix(prefix) {
  const cleaned = (prefix || "dDexter").replace(/^\/+|\/+$/g, "");
  return cleaned.length > 0 ? cleaned : "dDexter";
}

function contentTypeFor(pathname) {
  const lower = pathname.toLowerCase();
  if (lower.endsWith(".html")) return "text/html; charset=utf-8";
  if (lower.endsWith(".js")) return "application/javascript; charset=utf-8";
  if (lower.endsWith(".css")) return "text/css; charset=utf-8";
  if (lower.endsWith(".json")) return "application/json; charset=utf-8";
  if (lower.endsWith(".svg")) return "image/svg+xml";
  if (lower.endsWith(".png")) return "image/png";
  if (lower.endsWith(".jpg") || lower.endsWith(".jpeg")) return "image/jpeg";
  if (lower.endsWith(".webp")) return "image/webp";
  if (lower.endsWith(".ico")) return "image/x-icon";
  return "application/octet-stream";
}

async function tryDexterR2(request, env, url) {
  if (!env.DEXTER_BUCKET) {
    return null;
  }

  if (!DEXTER_HOSTS.has(url.hostname.toLowerCase())) {
    return null;
  }

  const prefix = normalizePrefix(env.DEXTER_PREFIX);
  const normalizedPath = url.pathname === "/" ? "/index.html" : url.pathname;
  const directKey = `${prefix}${normalizedPath}`;
  let object = await env.DEXTER_BUCKET.get(directKey);

  if (!object && !normalizedPath.includes(".")) {
    object = await env.DEXTER_BUCKET.get(`${prefix}/index.html`);
  }

  if (!object) {
    return null;
  }

  const headers = new Headers();
  object.writeHttpMetadata(headers);
  headers.set("etag", object.httpEtag);
  if (!headers.has("content-type")) {
    headers.set("content-type", contentTypeFor(normalizedPath));
  }

  return new Response(object.body, {
    status: 200,
    headers,
  });
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);

    if (url.pathname === "/favicon.ico" || url.pathname === "/favicon.svg") {
      const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><rect width="64" height="64" rx="12" fill="#111827"/><path d="M16 48V16h10l12 20V16h10v32H38L26 28v20H16z" fill="#f3f4f6"/></svg>`;
      return new Response(svg, {
        status: 200,
        headers: {
          "content-type": "image/svg+xml; charset=utf-8",
          "cache-control": "public, max-age=86400"
        }
      });
    }

    if (url.pathname.startsWith("/api/") || url.pathname.startsWith("/hubs/")) {
      const originBase = (env.API_ORIGIN || "https://api.wise-ravens.com").replace(/\/+$/, "");
      const upstreamUrl = `${originBase}${url.pathname}${url.search}`;
      const upstreamRequest = new Request(upstreamUrl, request);
      return fetch(upstreamRequest);
    }

    const dexterResponse = await tryDexterR2(request, env, url);
    if (dexterResponse) {
      return dexterResponse;
    }

    const isAssetPath = /\/[^/]+\.[^/]+$/.test(url.pathname);
    if (isAssetPath) {
      return env.ASSETS.fetch(request);
    }

    const spaRequest = new Request(new URL("/index.html", url), request);
    return env.ASSETS.fetch(spaRequest);
  },
};
