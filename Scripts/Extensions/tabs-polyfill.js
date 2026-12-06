(() => {
    if (!globalThis.chrome || !chrome.tabs || !chrome.tabs.query)
        return;

    const preferredUrl = __PREFERRED_URL__;
    const preferredTitle = __PREFERRED_TITLE__;
    const originalQuery = globalThis.__fluentBrowserOriginalTabsQuery
        || chrome.tabs.query.bind(chrome.tabs);
    globalThis.__fluentBrowserOriginalTabsQuery = originalQuery;

    function isExtensionPage(url) {
        if (!url || typeof url !== "string")
            return false;
        return url.startsWith("chrome-extension://")
            || url.startsWith("edge-extension://")
            || url.startsWith("extension://")
            || url.startsWith("about:")
            || url.startsWith("chrome://")
            || url.startsWith("edge://");
    }

    function scoreTab(tab) {
        const url = tab && tab.url ? String(tab.url) : "";
        if (!url || isExtensionPage(url))
            return -1;
        if (preferredUrl && url === preferredUrl)
            return 100;
        try {
            if (preferredUrl) {
                const a = new URL(url);
                const b = new URL(preferredUrl);
                if (a.hostname === b.hostname)
                    return 80;
            }
        } catch (_) {}
        if (/youtube\.com|youtu\.be|youtube-nocookie\.com/i.test(url))
            return 60;
        return 10;
    }

    function pickTabs(tabs, wantsActive) {
        const list = Array.isArray(tabs) ? tabs.slice() : [];
        const pageTabs = list.filter(t => scoreTab(t) >= 0);
        if (!wantsActive)
            return pageTabs.length ? pageTabs : list.filter(t => !isExtensionPage(t && t.url));

        pageTabs.sort((a, b) => scoreTab(b) - scoreTab(a));
        if (pageTabs.length > 0)
            return [pageTabs[0]];

        if (preferredUrl && !isExtensionPage(preferredUrl)) {
            return [{
                id: -1,
                index: 0,
                active: true,
                url: preferredUrl,
                title: preferredTitle || preferredUrl,
                status: "complete",
                windowId: 1
            }];
        }
        return [];
    }

    chrome.tabs.query = function(queryInfo, callback) {
        const qi = queryInfo && typeof queryInfo === "object"
            ? { ...queryInfo }
            : {};
        const wantsActive = qi.active === true;
        if (wantsActive)
            delete qi.active;
        delete qi.currentWindow;
        delete qi.lastFocusedWindow;

        const finish = (tabs) => {
            const result = pickTabs(tabs, wantsActive);
            if (typeof callback === "function")
                callback(result);
            return result;
        };

        try {
            const ret = originalQuery(qi, typeof callback === "function"
                ? (tabs) => finish(tabs)
                : undefined);

            if (ret && typeof ret.then === "function")
                return ret.then(finish);

            return ret;
        } catch (err) {
            const fallback = pickTabs([], wantsActive);
            if (typeof callback === "function")
                callback(fallback);
            return Promise.resolve(fallback);
        }
    };
})();