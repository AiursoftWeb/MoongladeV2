(() => {
    const siteTheme = document.currentScript.dataset.defaultTheme === 'modern' ? 'modern' : 'classic';
    const root = document.documentElement;
    root.dataset.blogTheme = siteTheme;
    const systemKey = 'moonglade.systemAppearance';
    const system = matchMedia('(prefers-color-scheme: dark)');
    const manualTheme = root.dataset.bsTheme || 'light';
    const palette = document.currentScript.dataset;
    for (const key of ['header', 'link', 'accent']) {
        if (/^#[a-f0-9]{6}$/i.test(palette[key])) {
            root.style.setProperty('--blog-' + key, palette[key]);
            if (key === 'accent') root.dataset.customAccent = '';
        }
    }
    let followSystem = false;
    function updateAppearance() {
        if (followSystem) root.dataset.bsTheme = system.matches ? 'dark' : 'light';
        const mode = root.dataset.bsTheme;
        document.querySelector('.blog-theme')?.setAttribute('aria-pressed', String(mode === 'dark'));
        document.getElementById('blog-system-theme')?.setAttribute('aria-pressed', String(followSystem));
        document.getElementById('doc-assistant-widget')?.classList.toggle('is-dark', mode === 'dark');
        document.querySelectorAll('[data-code-theme]').forEach(style => {
            style.media = style.dataset.codeTheme === mode ? 'all' : 'not all';
        });
    }
    function setSystem(enabled) {
        followSystem = enabled;
        try {
            if (enabled) localStorage.setItem(systemKey, '1');
            else localStorage.removeItem(systemKey);
        } catch { /* Keep the choice for this page. */ }
        updateAppearance();
    }
    try { followSystem = localStorage.getItem(systemKey) === '1'; } catch { /* Use manual selection. */ }
    updateAppearance();
    system.addEventListener('change', updateAppearance);

    document.addEventListener('DOMContentLoaded', () => {
        updateAppearance();
        let lastManual = manualTheme;
        document.getElementById('blog-system-theme').addEventListener('click', () => {
            if (followSystem) root.dataset.bsTheme = lastManual;
            else lastManual = root.dataset.bsTheme;
            setSystem(!followSystem);
        });
        document.addEventListener('blog-manual-theme', () => {
            lastManual = root.dataset.bsTheme;
            setSystem(false);
        });
    });
    window.addEventListener('storage', event => {
        if (event.key === systemKey || event.key === null) {
            followSystem = event.newValue === '1';
            if (!followSystem) root.dataset.bsTheme = manualTheme;
            updateAppearance();
        }
    });
    window.addEventListener('pageshow', event => {
        if (event.persisted) updateAppearance();
    });
})();
