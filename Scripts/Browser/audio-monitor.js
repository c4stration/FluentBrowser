(() => {
    if (window.top !== window.self)
        return;

    const media = new Set();
    let previousState = null;

    const isPlaying = element =>
        !element.paused &&
        !element.ended &&
        !element.muted &&
        element.volume > 0;

    const update = () => {
        const playing = [...media].some(isPlaying);

        if (playing === previousState)
            return;

        previousState = playing;
        window.chrome.webview.postMessage(
            __AUDIO_PLAYBACK_MESSAGE_PREFIX__ + playing);
    };

    const register = element => {
        if (!(element instanceof HTMLMediaElement) ||
            media.has(element)) {
            return;
        }

        media.add(element);

        for (const event of [
            "play",
            "playing",
            "pause",
            "ended",
            "emptied",
            "volumechange"
        ]) {
            element.addEventListener(event, update);
        }

        update();
    };

    const scan = root => {
        if (root instanceof HTMLMediaElement)
            register(root);

        root.querySelectorAll?.("audio, video")
            .forEach(register);
    };

    const observer = new MutationObserver(records => {
        for (const record of records) {
            for (const node of record.addedNodes)
                scan(node);
        }
    });

    scan(document);
    observer.observe(document, {
        childList: true,
        subtree: true
    });

    document.addEventListener(
        "DOMContentLoaded",
        () => scan(document),
        { once: true }
    );
})();