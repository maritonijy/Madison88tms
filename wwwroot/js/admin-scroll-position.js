(() => {
    "use strict";

    // This file is loaded by both shared layouts and standalone pages so all
    // scroll preservation uses one implementation.
    if (window.M88ScrollState) return;

    const storageKey = "madison88-scroll-state-v3";
    const maximumAgeMs = 60_000;
    let activeState = null;
    let transitionTimer = null;
    let mutationTimer = null;
    let observer = null;
    let restoring = false;

    try {
        // Prevent the browser from restoring a competing position after our
        // own state has been applied on a refreshed page.
        window.history.scrollRestoration = "manual";
    } catch {
        // Some embedded browsers do not expose scrollRestoration.
    }

    const isFinitePosition = value => Number.isFinite(value) && value >= 0;

    function elementPath(element) {
        const parts = [];
        let current = element;
        while (current && current.parentElement && current !== document.body) {
            let index = 1;
            let sibling = current;
            while ((sibling = sibling.previousElementSibling)) index += 1;
            parts.unshift(`${current.tagName.toLowerCase()}:nth-child(${index})`);
            current = current.parentElement;
        }
        return parts.join(" > ");
    }

    function elementKey(element) {
        if (element.id) return `id:${element.id}`;
        if (element.dataset.scrollKey) return `data:${element.dataset.scrollKey}`;
        return `path:${elementPath(element)}`;
    }

    function findElement(key) {
        if (key.startsWith("id:")) return document.getElementById(key.slice(3));
        if (key.startsWith("data:")) {
            const value = key.slice(5).replace(/\\/g, "\\\\").replace(/"/g, '\\"');
            return document.querySelector(`[data-scroll-key="${value}"]`);
        }

        try {
            return document.querySelector(key.slice(5));
        } catch {
            return null;
        }
    }

    function isScrollable(element) {
        if (!(element instanceof HTMLElement)) return false;
        const style = window.getComputedStyle(element);
        const vertical = element.scrollHeight > element.clientHeight + 1
            && /(auto|scroll|overlay)/.test(style.overflowY);
        const horizontal = element.scrollWidth > element.clientWidth + 1
            && /(auto|scroll|overlay)/.test(style.overflowX);
        return vertical || horizontal || element.scrollTop > 0 || element.scrollLeft > 0;
    }

    function getFocusableKey(element) {
        if (!(element instanceof Element)) return null;
        return element.id ? `id:${element.id}` : element.dataset.scrollFocusKey
            ? `focus:${element.dataset.scrollFocusKey}` : elementPath(element);
    }

    function findFocusable(key) {
        if (!key) return null;
        if (key.startsWith("id:")) return document.getElementById(key.slice(3));
        if (key.startsWith("focus:")) {
            const value = key.slice(6).replace(/\\/g, "\\\\").replace(/"/g, '\\"');
            return document.querySelector(`[data-scroll-focus-key="${value}"]`);
        }
        try {
            return document.querySelector(key);
        } catch {
            return null;
        }
    }

    function capture() {
        const containers = [];
        for (const element of document.querySelectorAll("*")) {
            if (!isScrollable(element)) continue;
            containers.push({
                key: elementKey(element),
                top: element.scrollTop,
                left: element.scrollLeft
            });
        }

        const active = document.activeElement;
        return {
            x: window.scrollX,
            y: window.scrollY,
            containers,
            focus: active && active !== document.body ? getFocusableKey(active) : null
        };
    }

    function restore(state) {
        if (!state || restoring) return;
        restoring = true;
        try {
            if (isFinitePosition(Number(state.x)) && isFinitePosition(Number(state.y))) {
                window.scrollTo({ left: Number(state.x), top: Number(state.y), behavior: "auto" });
            }

            for (const item of state.containers || []) {
                const element = findElement(item.key);
                if (!element) continue;
                if (isFinitePosition(Number(item.top))) element.scrollTop = Number(item.top);
                if (isFinitePosition(Number(item.left))) element.scrollLeft = Number(item.left);
            }

            const focus = findFocusable(state.focus);
            if (focus && typeof focus.focus === "function") focus.focus({ preventScroll: true });
        } finally {
            restoring = false;
        }
    }

    function restoreRepeatedly(state) {
        const restoreAt = delay => window.setTimeout(() => {
            window.requestAnimationFrame(() => restore(state));
        }, delay);
        restoreAt(0);
        restoreAt(40);
        restoreAt(120);
        restoreAt(300);
        restoreAt(700);
        restoreAt(950);
    }

    function save(state, options = {}) {
        try {
            window.sessionStorage.setItem(storageKey, JSON.stringify({
                ...state,
                destinationPath: options.destinationPath ?? null,
                restoreAnyPath: options.restoreAnyPath === true,
                sourcePath: options.sourcePath ?? window.location.pathname,
                savedAt: Date.now()
            }));
        } catch {
            // Scroll preservation is best effort when storage is unavailable.
        }
    }

    function readPending() {
        try {
            const raw = window.sessionStorage.getItem(storageKey);
            window.sessionStorage.removeItem(storageKey);
            return raw ? JSON.parse(raw) : null;
        } catch {
            return null;
        }
    }

    function clear() {
        try { window.sessionStorage.removeItem(storageKey); } catch { }
    }

    function finishTransition() {
        if (transitionTimer) window.clearTimeout(transitionTimer);
        transitionTimer = window.setTimeout(() => {
            if (observer) observer.disconnect();
            observer = null;
            activeState = null;
            clear();
        }, 1_000);
    }

    function begin(state = capture()) {
        activeState = state;
        if (!observer && document.body) {
            observer = new MutationObserver(() => {
                if (restoring || !activeState) return;
                window.clearTimeout(mutationTimer);
                mutationTimer = window.setTimeout(() => restore(activeState), 40);
            });
            observer.observe(document.body, { childList: true, subtree: true });
        }

        restoreRepeatedly(state);
        finishTransition();
        return state;
    }

    function preserveSamePageAction() {
        const state = begin(capture());
        save(state, { destinationPath: window.location.pathname });
    }

    function handleLink(event, link) {
        if (event.defaultPrevented || event.button > 0 || link.target === "_blank"
            || link.origin !== window.location.origin || event.metaKey || event.ctrlKey
            || event.shiftKey || event.altKey) return;

        const destination = new URL(link.href, window.location.href);
        const samePath = destination.pathname === window.location.pathname;
        const sameDocument = samePath && destination.search === window.location.search;
        const hasAnchor = Boolean(destination.hash && destination.hash !== "#");

        if (sameDocument && hasAnchor) {
            // Anchor navigation is intentional. Let the browser jump normally.
            clear();
            return;
        }

        if (link.getAttribute("href") === "#") event.preventDefault();

        if (samePath) {
            const state = begin(capture());
            save(state, { destinationPath: destination.pathname });
        } else {
            clear();
            begin(capture());
        }
    }

    function handleSubmit(event) {
        const form = event.target;
        if (!(form instanceof HTMLFormElement) || form.id === "logoutForm") return;
        const target = event.submitter?.getAttribute("formtarget")
            || form.getAttribute("target") || "_self";
        if (target !== "_self") return;

        const state = begin(capture());
        const isAuthPage = document.body?.classList.contains("auth-landing");
        const resetsScroll = form.dataset.scrollReset === "true";
        if (!isAuthPage && !resetsScroll) {
            // Non-auth POST actions commonly redirect through a different
            // endpoint before returning to the same page (settings, filters,
            // account edits, and deletes). Restore after that redirect too.
            save(state, { destinationPath: window.location.pathname });
        } else {
            clear();
        }

    }

    function handlePageReady() {
        const pending = readPending();
        if (!pending) return;
        const age = Date.now() - Number(pending.savedAt || 0);
        const hasSourcePath = typeof pending.sourcePath === "string" && pending.sourcePath.length > 0;
        const sourceMatches = pending.sourcePath === window.location.pathname;
        const pathMatches = pending.restoreAnyPath
            || (hasSourcePath
                ? sourceMatches
                : !pending.destinationPath || pending.destinationPath === window.location.pathname);
        if (age > maximumAgeMs || !pathMatches) return;
        begin(pending);
    }

    window.M88ScrollState = Object.freeze({ capture, restore, begin, save, clear, finish: finishTransition });

    document.addEventListener("click", event => {
        const target = event.target;
        const link = target instanceof Element ? target.closest("a[href]") : null;
        if (link) handleLink(event, link);
        else if (target instanceof Element) {
            const button = target.closest("button, [role='button']");
            if (!button || button.closest("[data-admin-logout], [data-role-logout], #logoutForm")) return;
            preserveSamePageAction();
        }
    }, true);
    document.addEventListener("change", event => {
        if (event.target instanceof Element && event.target.closest("#logoutForm")) return;
        // This also covers scripts that call HTMLFormElement.submit(), which
        // intentionally bypasses the submit event.
        preserveSamePageAction();
    }, true);
    document.addEventListener("submit", handleSubmit, true);
    window.addEventListener("pagehide", event => {
        if (event.persisted) return;
        // Native form.submit() and browser navigation can bypass the submit
        // event. The source route prevents this fallback from restoring on a
        // genuinely different page.
        save(capture(), { sourcePath: window.location.pathname });
    });
    window.addEventListener("pageshow", handlePageReady);
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", handlePageReady, { once: true });
    else handlePageReady();
})();
