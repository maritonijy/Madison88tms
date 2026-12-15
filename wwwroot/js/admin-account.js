(() => {
    const storageKey = "madison88-theme";
    const root = document.documentElement;
    const themeToggle = document.querySelector("[data-admin-theme-toggle]");
    const logoutButton = document.querySelector("[data-admin-logout]");
    const logoutForm = document.getElementById("logoutForm");

    const systemTheme = window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
    let storedTheme;
    try {
        storedTheme = localStorage.getItem(storageKey);
    } catch (error) {
        console.error("Unable to read the saved theme preference.", error);
    }

    function applyTheme(theme, persist) {
        root.dataset.theme = theme;
        themeToggle?.setAttribute("aria-label", `Switch to ${theme === "dark" ? "light" : "dark"} theme`);
        window.dispatchEvent(new CustomEvent("madison88-theme-change", { detail: { theme } }));
        if (!persist) return;
        try {
            localStorage.setItem(storageKey, theme);
        } catch (error) {
            console.error("Unable to save the theme preference.", error);
        }
    }

    applyTheme(storedTheme === "light" || storedTheme === "dark" ? storedTheme : systemTheme, false);

    themeToggle?.addEventListener("click", () => {
        applyTheme(root.dataset.theme === "dark" ? "light" : "dark", true);
    });

    logoutButton?.addEventListener("click", () => {
        if (!logoutForm) {
            console.error("Logout is unavailable because the logout form is missing.");
            return;
        }
        logoutButton.disabled = true;
        if (typeof logoutForm.requestSubmit === "function") logoutForm.requestSubmit();
        else HTMLFormElement.prototype.submit.call(logoutForm);
    });
})();
