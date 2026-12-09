(() => {
    const shell = document.querySelector(".admin-shell");
    const toggle = document.querySelector("[data-admin-sidebar-toggle]");
    if (!shell || !toggle) return;

    const storageKey = "madison88-admin-sidebar";

    function apply(collapsed) {
        shell.classList.toggle("is-collapsed", collapsed);
        toggle.setAttribute("aria-expanded", String(!collapsed));
        toggle.setAttribute("title", collapsed ? "Show sidebar (Ctrl+Shift+S)" : "Hide sidebar (Ctrl+Shift+S)");
    }

    let stored;
    try {
        stored = localStorage.getItem(storageKey);
    } catch (error) {
        console.error("Unable to read the saved sidebar preference.", error);
    }

    apply(stored === "collapsed");

    toggle.addEventListener("click", () => {
        const collapsed = !shell.classList.contains("is-collapsed");
        apply(collapsed);
        try {
            localStorage.setItem(storageKey, collapsed ? "collapsed" : "expanded");
        } catch (error) {
            console.error("Unable to save the sidebar preference.", error);
        }
    });

    document.addEventListener("keydown", event => {
        if (event.ctrlKey && event.shiftKey && (event.key === "S" || event.key === "s")) {
            event.preventDefault();
            toggle.click();
        }
    });
})();
