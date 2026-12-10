// The account pages (login, Ditt konto) render statically, so the menu button's Blazor
// click handler never runs there. On those pages this script opens and closes the drawer
// by toggling a class on <body>; interactive pages don't render the data attribute.
(function () {
    const openClass = 'fs-static-nav-open';
    document.addEventListener('click', function (e) {
        const toggle = e.target.closest('[data-fs-static-menu]');
        if (toggle) {
            document.body.classList.toggle(openClass);
            return;
        }
        if (!document.body.classList.contains(openClass)) return;
        // Close when a link in the menu is followed or the user taps outside the menu.
        if (e.target.closest('.fs-drawer a') || !e.target.closest('.fs-drawer')) {
            document.body.classList.remove(openClass);
        }
    });
    document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape') document.body.classList.remove(openClass);
    });
})();
