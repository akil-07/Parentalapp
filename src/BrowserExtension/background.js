const AGENT_ENDPOINT = "http://127.0.0.1:17429/history";

function detectBrowser() {
  const ua = navigator.userAgent;
  if (ua.includes("Edg/")) return "Edge";
  if (ua.includes("Brave")) return "Brave";
  if (ua.includes("Chrome/")) return "Chrome";
  return "Browser";
}

chrome.webNavigation.onCommitted.addListener(async (details) => {
  if (details.frameId !== 0) return;
  if (!details.url || (!details.url.startsWith("http://") && !details.url.startsWith("https://"))) {
    return;
  }

  let title = "";
  try {
    const tab = await chrome.tabs.get(details.tabId);
    title = tab?.title ?? "";
  } catch {
    // Tab may already be closed
  }

  try {
    await fetch(AGENT_ENDPOINT, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        url: details.url,
        title,
        browser: detectBrowser(),
        visitedAtUtc: new Date().toISOString()
      })
    });
  } catch {
    // Agent service may be restarting; SQLite history sync acts as backup.
  }
});
