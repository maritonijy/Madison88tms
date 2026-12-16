(() => {
    const root = document.documentElement;
    let theme = null;

    try {
        theme = localStorage.getItem("madison88-theme");
    } catch {
        // Fall back to the system preference when storage is unavailable.
    }

    if (theme !== "light" && theme !== "dark") {
        theme = window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
    }

    root.dataset.theme = theme;

    // Printed pages and browser "Save as PDF" output must use white paper,
    // regardless of the screen theme selected by the user.
    let screenTheme = theme;
    window.addEventListener("beforeprint", () => {
        screenTheme = root.dataset.theme || theme;
        root.dataset.theme = "light";
    });
    window.addEventListener("afterprint", () => {
        root.dataset.theme = screenTheme;
    });
})();
