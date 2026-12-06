(() => {
    const meta = [
        ...document.querySelectorAll(
            'meta[name="theme-color"]'
        )
    ].find(
        m => !m.media ||
        matchMedia(m.media).matches
    );

    return meta?.content ?? null;
})();