const GITHUB_OWNER = "narotechindia-code";
const GITHUB_REPO = "android-xyd";
const SETUP_ASSET_NAME = "Android-XYD-Setup-x64.exe";

async function fetchLatestRelease() {
  const apiUrl = `https://api.github.com/repos/${GITHUB_OWNER}/${GITHUB_REPO}/releases/latest`;
  const resp = await fetch(apiUrl, {
    headers: {
      "User-Agent": "AndroidXYD-Website/1.0",
      "Accept": "application/vnd.github+json"
    },
    cf: { cacheTtl: 180, cacheEverything: true }
  });

  if (!resp.ok) {
    return {
      available: false,
      version: "0.1.0",
      downloadUrl: `https://github.com/${GITHUB_OWNER}/${GITHUB_REPO}/releases/latest`,
      releaseUrl: `https://github.com/${GITHUB_OWNER}/${GITHUB_REPO}/releases`,
      sizeBytes: 71853086,
      publishedAt: null,
      notes: "Smart Lightweight Installer (~70 MB) — automatically downloads and configures Android 17 (API 37) + WHPX Emulator on first launch."
    };
  }

  const data = await resp.json();
  const assets = Array.isArray(data.assets) ? data.assets : [];
  const exeAsset = assets.find(a => a.name === SETUP_ASSET_NAME)
    || assets.find(a => a.name && a.name.endsWith(".exe"));

  return {
    available: Boolean(exeAsset),
    version: (data.tag_name || "0.1.0").replace(/^v/i, ""),
    downloadUrl: exeAsset ? exeAsset.browser_download_url : data.html_url,
    releaseUrl: data.html_url,
    sizeBytes: exeAsset ? exeAsset.size : 0,
    publishedAt: data.published_at || null,
    notes: data.body || ""
  };
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);

    if (url.pathname === "/api/latest-release") {
      const info = await fetchLatestRelease();
      return new Response(JSON.stringify(info), {
        headers: {
          "content-type": "application/json; charset=utf-8",
          "cache-control": "public, max-age=120"
        }
      });
    }

    if (url.pathname === "/download/latest") {
      const info = await fetchLatestRelease();
      return Response.redirect(info.downloadUrl, 302);
    }

    return env.ASSETS.fetch(request);
  }
};
