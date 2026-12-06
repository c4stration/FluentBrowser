(() => {
    if (window.__fluentBrowserZoomInputInstalled)
        return;

    window.__fluentBrowserZoomInputInstalled = true;

    const post = command =>
        window.chrome?.webview?.postMessage(command);

    window.addEventListener("wheel", event => {
        if (!event.ctrlKey || event.deltaY === 0)
            return;

        event.preventDefault();

        post(event.deltaY < 0
            ? "fluentbrowser-zoom-in"
            : "fluentbrowser-zoom-out");
    }, { capture: true, passive: false });

    window.addEventListener("keydown", event => {
        if (!event.ctrlKey || event.altKey || event.metaKey)
            return;

        let command = null;

        if (event.key === "+" ||
            event.key === "=" ||
            event.code === "NumpadAdd") {
            command = "fluentbrowser-zoom-in";
        } else if (event.key === "-" ||
                   event.key === "_" ||
                   event.code === "NumpadSubtract") {
            command = "fluentbrowser-zoom-out";
        } else if (event.key === "0" ||
                   event.code === "Numpad0") {
            command = "fluentbrowser-zoom-reset";
        }

        if (!command)
            return;

        event.preventDefault();
        event.stopPropagation();
        post(command);
    }, true);
})();