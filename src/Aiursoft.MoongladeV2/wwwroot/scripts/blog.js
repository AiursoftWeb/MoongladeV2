(() => {
    const theme = document.querySelector('.blog-theme');
    theme.addEventListener('click', async () => {
        const dark = theme.getAttribute('aria-pressed') !== 'true';
        const next = dark ? 'dark' : 'light';
        theme.disabled = true;
        try {
            const response = await fetch('/api/switch-theme', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ theme: next })
            });
            if (!response.ok) throw new Error(response.statusText);
            document.documentElement.dataset.bsTheme = next;
            document.dispatchEvent(new Event('blog-manual-theme'));
        } catch {
            window.alert(theme.dataset.error);
        } finally {
            theme.disabled = false;
        }
    });

    document.querySelector('.classic-sort select')?.addEventListener('change', event => {
        location.assign(event.target.value);
    });

    const menu = document.querySelector('#blog-navbar-content');
    document.addEventListener('keydown', event => {
        if (event.key !== '/' || event.ctrlKey || event.altKey || event.metaKey || event.defaultPrevented ||
            event.target.isContentEditable || event.target.closest('input, textarea, select, dialog, [role="textbox"]')) return;
        event.preventDefault();
        const search = menu.querySelector('input');
        if (menu.offsetWidth) {
            search.focus();
        } else {
            menu.addEventListener('shown.bs.collapse', () => search.focus(), { once: true });
            document.querySelector('.blog-header .navbar-toggler').click();
        }
    });

    const filter = document.querySelector('#tag-filter');
    filter?.addEventListener('input', () => {
        const query = filter.value.trim().toLocaleLowerCase();
        const tags = document.querySelectorAll('.tag-directory a');
        tags.forEach(tag => tag.hidden = !tag.dataset.tag.toLocaleLowerCase().includes(query));
        document.querySelector('#no-tags').hidden = !!document.querySelector('.tag-directory a:not([hidden])');
    });
})();
