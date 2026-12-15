(() => {
    "use strict";

    if (window.M88SamePageNavigation) return;

    const busyAttribute = "data-same-page-busy";

    function isPlainSamePageNavigation(event, link) {
        if (event.defaultPrevented || event.button > 0 || event.metaKey || event.ctrlKey
            || event.shiftKey || event.altKey || link.target === "_blank") return false;
        const destination = new URL(link.href, window.location.href);
        return destination.origin === window.location.origin
            && destination.pathname === window.location.pathname;
    }

    function regionFor(pagination) {
        return pagination?.closest(".records-card") || pagination?.parentElement;
    }

    function targetRegionFor(documentFragment, pagination) {
        const route = pagination.dataset.paginationRoute;
        const targetPagination = [...documentFragment.querySelectorAll("[data-ajax-pagination]")]
            .find(item => !route || item.dataset.paginationRoute === route);
        return regionFor(targetPagination);
    }

    function setBusy(region, busy) {
        if (!region) return;
        if (busy) region.setAttribute(busyAttribute, "true");
        else region.removeAttribute(busyAttribute);
    }

    async function navigate(event, link, pagination) {
        if (!isPlainSamePageNavigation(event, link)) return;

        const region = regionFor(pagination);
        if (!region || region.getAttribute(busyAttribute) === "true") {
            event.preventDefault();
            return;
        }

        event.preventDefault();
        const destination = new URL(link.href, window.location.href);
        const scrollState = window.M88ScrollState?.capture();
        setBusy(region, true);

        try {
            const response = await fetch(destination.href, {
                credentials: "same-origin",
                headers: {
                    "Accept": "text/html",
                    "X-Requested-With": "XMLHttpRequest"
                }
            });
            if (!response.ok) throw new Error(`Pagination failed (${response.status}).`);

            const html = await response.text();
            const documentFragment = new DOMParser().parseFromString(html, "text/html");
            const nextRegion = targetRegionFor(documentFragment, pagination);
            if (!nextRegion) throw new Error("The updated page section was not found.");

            region.innerHTML = nextRegion.innerHTML;
            window.history.pushState({ samePagePagination: true }, "", destination.href);
            window.M88ScrollState?.begin(scrollState);
            window.requestAnimationFrame(() => window.M88ScrollState?.restore(scrollState));
        } catch (error) {
            console.error("The page section could not be updated without a reload.", error);
            const notice = document.createElement("p");
            notice.className = "admin-notice admin-notice-error";
            notice.setAttribute("role", "alert");
            notice.textContent = "This page could not be updated. Please try again.";
            region.prepend(notice);
        } finally {
            setBusy(region, false);
            window.M88ScrollState?.finish();
        }
    }

    document.addEventListener("click", event => {
        const target = event.target;
        const link = target instanceof Element ? target.closest("[data-ajax-pagination] a[href]") : null;
        if (!link) return;
        void navigate(event, link, link.closest("[data-ajax-pagination]"));
    }, true);

    window.addEventListener("popstate", () => {
        // Browser back/forward for a same-page pagination state is handled by
        // the normal link path only when the user activates a link. Keep the
        // current document stable instead of forcing a full reload here.
    });

    window.M88SamePageNavigation = Object.freeze({ navigate });
})();
