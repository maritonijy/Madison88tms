(() => {
    const menuToggle = document.querySelector(".role-account-menu-toggle");
    const menuPanel = document.getElementById("roleAccountMenu");
    const themeToggle = document.querySelector("[data-theme-toggle]");
    const logoutButton = document.querySelector("[data-logout]");
    const logoutForm = document.getElementById("logoutForm");

    if (!themeToggle) return;

    const storageKey = "madison88-theme";
    let storedTheme;
    try {
        storedTheme = localStorage.getItem(storageKey);
    } catch (error) {
        console.error("Unable to read the saved theme preference.", error);
    }
    const systemTheme = window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";

    function applyTheme(theme) {
        document.documentElement.dataset.theme = theme;
        const themeLabel = themeToggle.querySelector("[data-theme-label]");
        if (themeLabel) themeLabel.textContent = theme === "dark" ? "Light theme" : "Dark theme";
        else themeToggle.textContent = theme === "dark" ? "Light Theme" : "Dark Theme";
        themeToggle.setAttribute("aria-label", `Switch to ${theme === "dark" ? "light" : "dark"} theme`);
    }

    const bootstrappedTheme = document.documentElement.dataset.theme;
    applyTheme(
        bootstrappedTheme === "light" || bootstrappedTheme === "dark"
            ? bootstrappedTheme
            : (storedTheme === "light" || storedTheme === "dark" ? storedTheme : systemTheme)
    );

    if (menuToggle && menuPanel) {
        menuToggle.addEventListener("click", () => {
            const isOpen = !menuPanel.hidden;
            menuPanel.hidden = isOpen;
            menuToggle.setAttribute("aria-expanded", String(!isOpen));
        });
    }

    themeToggle.addEventListener("click", () => {
        const nextTheme = document.documentElement.dataset.theme === "dark" ? "light" : "dark";
        try {
            localStorage.setItem(storageKey, nextTheme);
        } catch (error) {
            console.error("Unable to save the theme preference.", error);
        }
        applyTheme(nextTheme);
    });

    logoutButton?.addEventListener("click", async () => {
        if (!logoutForm) {
            console.error("Logout is unavailable because the logout form is missing.");
            return;
        }
        if (typeof window.confirmAction !== "function") {
            console.error("Logout is unavailable because the confirmation dialog is not loaded.");
            return;
        }
        logoutButton.disabled = true;
        try {
            const confirmed = await window.confirmAction({
                title: "Log out",
                message: "Are you sure you want to log out?",
                confirmFirst: true
            });
            if (confirmed) {
                if (menuPanel && menuToggle) {
                    menuPanel.hidden = true;
                    menuToggle.setAttribute("aria-expanded", "false");
                }
                if (typeof logoutForm.requestSubmit === "function") logoutForm.requestSubmit();
                else HTMLFormElement.prototype.submit.call(logoutForm);
            }
        } catch (error) {
            console.error("Logout could not be confirmed.", error);
        } finally {
            logoutButton.disabled = false;
        }
    });

    document.addEventListener("click", event => {
        if (menuPanel && menuToggle && event.target instanceof Node && !menuPanel.contains(event.target) && !menuToggle.contains(event.target)) {
            menuPanel.hidden = true;
            menuToggle.setAttribute("aria-expanded", "false");
        }
    });

    document.addEventListener("keydown", event => {
        if (menuToggle && menuPanel && event.key === "Escape" && !menuPanel.hidden) {
            menuPanel.hidden = true;
            menuToggle.setAttribute("aria-expanded", "false");
            menuToggle.focus({ preventScroll: true });
        }
    });
})();
