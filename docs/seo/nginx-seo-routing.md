# Nginx Dynamic SEO & Bot Pre-Rendering Config (`bazarazad.shop`)

This snippet routes `https://bazarazad.shop/sitemap.xml` and crawler requests for `/product/*` and `/category/*` to the ASP.NET Core backend (`https://api.bazarazad.shop`), while serving the SPA (`index.html`) directly to human browsers.

```nginx
# Place inside the `http { ... }` block:
map $http_user_agent $is_seo_bot {
    default 0;
    ~*(Googlebot|bingbot|Torob|Emalls|TelegramBot|WhatsApp|Twitterbot|facebookexternalhit) 1;
}

# Place inside the `server { server_name bazarazad.shop www.bazarazad.shop; ... }` block:
location = /sitemap.xml {
    proxy_pass https://api.bazarazad.shop/api/Seo/sitemap.xml;
    proxy_ssl_server_name on;
    proxy_set_header Host api.bazarazad.shop;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
}

location @seo_prerender {
    proxy_pass https://api.bazarazad.shop/api/Seo/render?path=$request_uri;
    proxy_ssl_server_name on;
    proxy_set_header Host api.bazarazad.shop;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header User-Agent $http_user_agent;
    add_header Vary "User-Agent" always;
}

location ~ ^/(product|category)/ {
    add_header Vary "User-Agent" always;
    if ($is_seo_bot) {
        error_page 418 = @seo_prerender;
        return 418;
    }
    try_files $uri $uri/ /index.html;
}

# Optional: also pre-render `/` and `/offers` for bots
location = / {
    add_header Vary "User-Agent" always;
    if ($is_seo_bot) {
        error_page 418 = @seo_prerender;
        return 418;
    }
    try_files /index.html =404;
}

location = /offers {
    add_header Vary "User-Agent" always;
    if ($is_seo_bot) {
        error_page 418 = @seo_prerender;
        return 418;
    }
    try_files $uri $uri/ /index.html;
}
```

## Notes
- `Vary: User-Agent` prevents upstream CDNs (e.g., ArvanCloud/Cloudflare) from serving cached bot HTML to human browsers or SPA HTML to crawlers.
- If `bazarazad.shop` and `api.bazarazad.shop` run on the same host/Docker network, you can replace the `https://api.bazarazad.shop` upstream target with the local backend upstream (e.g. `http://127.0.0.1:8080`) while keeping `proxy_set_header Host api.bazarazad.shop;`.
