// Dismisses transient feedback messages (sign-in errors, save notices, alerts) after a few
// seconds so they never sit on the screen forever. Hovering or focusing a message pauses the timer.
(() => {
    const LIFETIME = 5000;
    const FADE = 320;
    const SELECTOR = [
        ".auth-errors",
        ".auth-notice",
        ".auth-status",
        ".records-alert",
        ".admin-notice",
        ".form-message",
        ".inline-message",
        ".validation-summary"
    ].join(",");

    const timers = new WeakMap();

    function clearTimer(element) {
        const timer = timers.get(element);
        if (timer) {
            window.clearTimeout(timer);
            timers.delete(element);
        }
    }

    function hide(element) {
        if (!element.isConnected || element.hidden) return;

        const finish = () => {
            element.hidden = true;
            element.dataset.autoDismissed = "true";
        };

        if (typeof element.animate !== "function") {
            finish();
            return;
        }

        element
            .animate([{ opacity: 1 }, { opacity: 0 }], { duration: FADE, easing: "ease" })
            .finished.then(finish)
            .catch(finish);
    }

    function schedule(element) {
        if (element.dataset.autoDismiss === "off" || element.tagName === "DIALOG") return;

        const text = (element.textContent || "").trim();

        // A message that we hid earlier is shown again when its text changes.
        if (text && element.hidden && element.dataset.autoDismissed === "true") {
            element.hidden = false;
            delete element.dataset.autoDismissed;
        }

        clearTimer(element);
        if (element.hidden || !text) return;

        timers.set(element, window.setTimeout(() => hide(element), LIFETIME));
    }

    function scheduleTree(root) {
        if (!(root instanceof Element)) return;
        if (root.matches(SELECTOR)) schedule(root);
        root.querySelectorAll(SELECTOR).forEach(schedule);
    }

    function start() {
        scheduleTree(document.body);

        const observer = new MutationObserver((mutations) => {
            const touched = new Set();
            for (const mutation of mutations) {
                // Showing a message (hidden removed) starts its countdown.
                if (mutation.type === "attributes") {
                    const shown = mutation.target.closest?.(SELECTOR);
                    if (shown && !shown.hidden && !touched.has(shown)) {
                        touched.add(shown);
                        schedule(shown);
                    }
                    continue;
                }

                const node = mutation.target.nodeType === 1
                    ? mutation.target
                    : mutation.target.parentElement;
                const message = node?.closest?.(SELECTOR);
                if (message && !touched.has(message)) {
                    touched.add(message);
                    schedule(message);
                }
                for (const added of mutation.addedNodes) {
                    if (added.nodeType === 1) scheduleTree(added);
                }
            }
        });

        observer.observe(document.body, {
            childList: true,
            subtree: true,
            characterData: true,
            attributes: true,
            attributeFilter: ["hidden"]
        });
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", start, { once: true });
    } else {
        start();
    }

    // Keep a message on screen while the reader is pointing at it or focused inside it.
    document.addEventListener("mouseover", (event) => {
        const message = event.target.closest?.(SELECTOR);
        if (message) clearTimer(message);
    });

    document.addEventListener("mouseout", (event) => {
        const message = event.target.closest?.(SELECTOR);
        if (message) schedule(message);
    });

    document.addEventListener("focusin", (event) => {
        const message = event.target.closest?.(SELECTOR);
        if (message) clearTimer(message);
    });

    document.addEventListener("focusout", (event) => {
        const message = event.target.closest?.(SELECTOR);
        if (message) schedule(message);
    });
})();
