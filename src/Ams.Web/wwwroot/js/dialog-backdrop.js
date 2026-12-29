(() => {
    const legacyBackdrops = new Set([
        'acd-backdrop',
        'ah-modal-overlay',
        'edp-backdrop',
        'edu-backdrop',
        'hw-viewer-overlay',
        'pw-overlay',
        'ti-overlay'
    ]);

    // A selection drag that ends outside a dialog can dispatch a click on its backdrop.
    // Stop backdrop clicks before Blazor delegates them; leave dialog content and menus alone.
    document.addEventListener('click', event => {
        const target = event.target;
        if (!(target instanceof Element)) return;

        if (Array.from(target.classList).some(name =>
            /(?:^|-)(?:modal|drawer)-(?:backdrop|overlay)$/.test(name) || legacyBackdrops.has(name))) {
            event.stopPropagation();
        }
    }, true);
})();
