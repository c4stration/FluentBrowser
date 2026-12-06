(() => {
    const token = __TOKEN__;
    const postMessage = chrome.webview.postMessage.bind(chrome.webview);
    const handlerFlag = "__fluentBrowserShortcutHandler";

    if (window[handlerFlag]) {
        window.removeEventListener("keydown", window[handlerFlag], true);
        document.removeEventListener("keydown", window[handlerFlag], true);
    }

    const handler = event => {
        const { altKey: alt, code, ctrlKey: ctrl, shiftKey: shift, metaKey: meta } = event;
        let shortcut = null;

        if (__NEW_TAB_CONDITION__) {
            shortcut = "new-tab";
        } else if (__CLOSE_TAB_CONDITION__) {
            shortcut = "close-tab";
        } else if (__REOPEN_TAB_CONDITION__) {
            shortcut = "reopen-tab";
        } else if (__FOCUS_ADDRESS_CONDITION__) {
            shortcut = "focus-address";
        } else if (__RELOAD_CONDITION__) {
            shortcut = "reload";
        } else if (__NEXT_TAB_CONDITION__) {
            shortcut = "next-tab";
        } else if (__PREVIOUS_TAB_CONDITION__) {
            shortcut = "previous-tab";
        } else if (__FIND_ON_PAGE_CONDITION__) {
            shortcut = "find-on-page";
        } else if (!ctrl && !shift && !alt) {
            shortcut = code === "F5" ? "reload-f5"
                : code === "F11" ? "fullscreen"
                : code === "F12" ? "dev-tools"
                : null;
        } else if (alt && !ctrl && !shift) {
            shortcut = code === "ArrowLeft" ? "back"
                : code === "ArrowRight" ? "forward"
                : null;
        } else if (ctrl && !alt) {
            shortcut = code === "KeyR" && shift ? "hard-reload"
                : (code === "Equal" || code === "NumpadAdd") ? "zoom-in"
                : (code === "Minus" || code === "NumpadSubtract") && !shift ? "zoom-out"
                : code === "Digit0" && !shift ? "zoom-reset"
                : code === "KeyD" && shift ? "duplicate-tab"
                : code === "KeyI" && shift ? "dev-tools-inspect"
                : code === "KeyU" && !shift ? "view-source"
                : code === "KeyP" && !shift ? "print"
                : code === "KeyE" && !shift ? "focus-address"
                : null;
        }

        if (shortcut === null)
            return;

        event.preventDefault();
        event.stopImmediatePropagation();
        postMessage(`fluentbrowser-shortcut:${token}:${shortcut}`);
    };

    window[handlerFlag] = handler;
    window.addEventListener("keydown", handler, true);
})();