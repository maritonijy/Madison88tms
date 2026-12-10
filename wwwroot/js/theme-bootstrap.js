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
})();
