const http = require("node:http");
const crypto = require("node:crypto");
const { chromium } = require("playwright");

const PORT = Number(process.env.PORT || 3100);
const API_KEY = (process.env.SCRAPER_WORKER_API_KEY || "").trim();
const PROXY_URL = (process.env.PROXY_URL || "").trim();
const PROXY_USERNAME = (process.env.PROXY_USERNAME || "").trim();
const PROXY_PASSWORD = (process.env.PROXY_PASSWORD || "").trim();
const TIMEOUT_MS = Math.min(Math.max(Number(process.env.TIMEOUT_MS || 25000), 5000), 60000);

let browserPromise = null;

async function getBrowser() {
  if (!browserPromise) {
    const launchOptions = {
      headless: true,
      args: [
        "--disable-blink-features=AutomationControlled",
        "--no-sandbox",
        "--disable-setuid-sandbox",
        "--disable-dev-shm-usage",
      ],
    };

    if (PROXY_URL) {
      launchOptions.proxy = {
        server: PROXY_URL,
        ...(PROXY_USERNAME ? { username: PROXY_USERNAME, password: PROXY_PASSWORD } : {}),
      };
    }

    browserPromise = chromium.launch(launchOptions).catch((err) => {
      browserPromise = null;
      throw err;
    });
  }
  return browserPromise;
}

function isApiKeyValid(headerValue) {
  if (!API_KEY) return true;
  if (typeof headerValue !== "string" || !headerValue) return false;
  const a = Buffer.from(headerValue.trim());
  const b = Buffer.from(API_KEY);
  return a.length === b.length && crypto.timingSafeEqual(a, b);
}

function validateExternalHttpUrl(rawUrl) {
  let parsed;
  try {
    parsed = new URL(rawUrl);
  } catch {
    return null;
  }

  if (parsed.protocol !== "http:" && parsed.protocol !== "https:") return null;
  const host = parsed.hostname.toLowerCase();
  if (
    host === "localhost" ||
    host.endsWith(".localhost") ||
    host.endsWith(".local") ||
    host.endsWith(".internal") ||
    /^(127\.|10\.|192\.168\.|169\.254\.|172\.(1[6-9]|2\d|3[01])\.|0\.)/.test(host) ||
    host === "::1"
  ) {
    return null;
  }

  return parsed;
}

function readJsonBody(req, maxBytes = 64 * 1024) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let total = 0;
    req.on("data", (chunk) => {
      total += chunk.length;
      if (total > maxBytes) {
        reject(new Error("Payload too large"));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on("end", () => {
      try {
        resolve(JSON.parse(Buffer.concat(chunks).toString("utf8")));
      } catch {
        reject(new Error("Invalid JSON body"));
      }
    });
    req.on("error", reject);
  });
}

async function scrapeProduct({ url, platform, externalProductId }) {
  const validated = validateExternalHttpUrl(url);
  if (!validated) {
    const err = new Error("Invalid or disallowed target URL.");
    err.statusCode = 400;
    throw err;
  }

  const browser = await getBrowser();
  const context = await browser.newContext({
    locale: "fa-IR",
    viewport: { width: 1366, height: 768 },
    userAgent:
      "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
  });

  await context.addInitScript(() => {
    Object.defineProperty(navigator, "webdriver", { get: () => undefined });
  });

  const page = await context.newPage();
  let capturedApiJson = null;

  try {
    if (platform === "digikala" && externalProductId) {
      page.on("response", async (response) => {
        if (capturedApiJson) return;
        const respUrl = response.url();
        if (
          respUrl.includes("api.digikala.com") &&
          respUrl.includes(`/v2/product/${externalProductId}`) &&
          response.status() === 200
        ) {
          try {
            const json = await response.json();
            if (json?.data?.product) {
              capturedApiJson = json;
            }
          } catch {
            // Ignore non-JSON or aborted body
          }
        }
      });
    }

    const targetUrl =
      platform === "digikala" && externalProductId
        ? `https://www.digikala.com/product/dkp-${externalProductId}/`
        : validated.toString();

    await page.goto(targetUrl, { waitUntil: "domcontentloaded", timeout: TIMEOUT_MS });

    // Wait briefly for Digikala's client-side v2 API XHR to settle
    const waitStart = Date.now();
    while (!capturedApiJson && Date.now() - waitStart < 6000) {
      await page.waitForTimeout(250);
    }

    if (capturedApiJson) {
      return capturedApiJson;
    }

    // Try in-page origin fetch using solved browser cookies & TLS fingerprint
    if (platform === "digikala" && externalProductId) {
      const apiPayload = await page.evaluate(async (id) => {
        try {
          const r = await fetch(`https://api.digikala.com/v2/product/${id}/`, {
            credentials: "include",
            headers: { Accept: "application/json", "x-web-client": "desktop" },
          });
          if (!r.ok) return { __status: r.status };
          return await r.json();
        } catch (e) {
          return { __error: String(e) };
        }
      }, externalProductId);

      if (apiPayload?.data?.product) {
        return apiPayload;
      }

      // Extract __NEXT_DATA__ or JSON-LD from rendered DOM
      const domFallback = await page.evaluate(() => {
        const nextEl = document.querySelector("#__NEXT_DATA__");
        if (nextEl?.textContent) {
          try {
            const parsed = JSON.parse(nextEl.textContent);
            const product =
              parsed?.props?.pageProps?.data?.product ||
              parsed?.props?.pageProps?.product;
            if (product) return { status: 200, data: { product } };
          } catch {}
        }

        for (const ld of document.querySelectorAll('script[type="application/ld+json"]')) {
          try {
            const data = JSON.parse(ld.textContent || "");
            const items = Array.isArray(data) ? data : data["@graph"] || [data];
            const prod = items.find((x) => x?.["@type"] === "Product");
            if (prod) {
              return {
                titleFa: prod.name,
                titleEn: prod.alternateName,
                description: prod.description,
                brand: prod.brand ? { name: prod.brand.name, logoUrl: prod.brand.logo } : undefined,
                galleryImages: Array.isArray(prod.image) ? prod.image : prod.image ? [prod.image] : [],
              };
            }
          } catch {}
        }
        return null;
      });

      if (domFallback) {
        return domFallback;
      }
    }

    const err = new Error("Could not extract Digikala product payload from page or XHR.");
    err.statusCode = 502;
    throw err;
  } finally {
    await page.close().catch(() => {});
    await context.close().catch(() => {});
  }
}

const server = http.createServer(async (req, res) => {
  if (req.method === "GET" && req.url === "/health") {
    res.writeHead(200, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ ok: true }));
    return;
  }

  if (req.method !== "POST" || (req.url !== "/scrape" && req.url !== "/")) {
    res.writeHead(404, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ error: "Not Found" }));
    return;
  }

  if (!isApiKeyValid(req.headers["x-api-key"])) {
    res.writeHead(401, { "Content-Type": "application/json" });
    res.end(JSON.stringify({ error: "Unauthorized" }));
    return;
  }

  try {
    const body = await readJsonBody(req);
    const result = await scrapeProduct(body);
    res.writeHead(200, { "Content-Type": "application/json; charset=utf-8" });
    res.end(JSON.stringify(result));
  } catch (err) {
    const status = err.statusCode || 502;
    res.writeHead(status, { "Content-Type": "application/json; charset=utf-8" });
    res.end(JSON.stringify({ error: err.message || "Scrape failed" }));
  }
});

server.listen(PORT, () => {
  console.log(`digikala-scraper-worker listening on :${PORT}`);
});
