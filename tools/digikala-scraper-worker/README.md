# Digikala Scraper Worker (Strategy 3 Fallback)

Lightweight Node + Playwright microservice implementing Strategy 3 for `ProductUrlImportService`.

Use this when your main API runs inside a minimal container without Chrome/Edge or runs on a non-Iranian server whose IP is blocked (`403`) by Digikala / ArvanCloud.

## Run locally or on an Iranian VPS

```bash
cd tools/digikala-scraper-worker
npm install
npx playwright install chromium
SCRAPER_WORKER_API_KEY="change-me" node server.js
```

## Configure RetailEcommerce Backend

In `appsettings.json` or environment variables:

```json
"CatalogImport": {
  "ScraperWorkerUrl": "http://localhost:3100/scrape",
  "ScraperWorkerApiKey": "change-me"
}
```
