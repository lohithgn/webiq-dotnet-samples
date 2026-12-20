(() => {
    const key = "webiq-movie-chat-session";
    let activeCitation;
    let closeTimer;
    let restoringFocus = false;

    function close(restoreFocus = false) {
        clearTimeout(closeTimer);
        if (!activeCitation) return;
        const pill = activeCitation.querySelector(".citation-pill");
        activeCitation.querySelector(".citation-preview").hidden = true;
        pill.setAttribute("aria-expanded", "false");
        activeCitation = undefined;
        if (restoreFocus) {
            restoringFocus = true;
            pill.focus();
            restoringFocus = false;
        }
    }

    function show(citation) {
        if (!citation || restoringFocus) return;
        clearTimeout(closeTimer);
        if (activeCitation === citation) return;
        close();
        activeCitation = citation;
        const pill = citation.querySelector(".citation-pill");
        pill.setAttribute("aria-expanded", "true");
        const preview = citation.querySelector(".citation-preview");
        preview.hidden = false;
        const bounds = pill.getBoundingClientRect();
        const left = Math.min(bounds.left, document.documentElement.clientWidth - preview.offsetWidth - 12);
        const top = bounds.bottom + preview.offsetHeight + 20 <= window.innerHeight
            ? bounds.bottom + 5 : Math.max(12, bounds.top - preview.offsetHeight - 5);
        preview.style.left = `${Math.max(12, left)}px`;
        preview.style.top = `${top}px`;
    }

    function scheduleClose(citation) {
        if (citation !== activeCitation) return;
        clearTimeout(closeTimer);
        closeTimer = setTimeout(() => {
            if (!citation.contains(document.activeElement) && !citation.matches(":hover")) close();
        }, 180);
    }

    document.addEventListener("keydown", event => {
        if (event.key === "Escape" && activeCitation) {
            close(activeCitation.contains(document.activeElement));
        }
        if (event.target.id === "message" && event.key === "Enter" &&
            !event.shiftKey && !event.isComposing && !event.repeat) {
            event.preventDefault();
            const form = event.target.form;
            const submit = form.querySelector('button[type="submit"]');
            if (!submit.disabled) form.requestSubmit(submit);
        }
    });
    document.addEventListener("click", event => {
        const citation = event.target.closest(".citation");
        if (event.target.closest(".citation-close")) close(true);
        else if (event.target.closest(".citation-pill")) show(citation);
        else if (!citation) close();
    });
    document.addEventListener("focusin", event => {
        if (event.target.closest(".citation-pill")) show(event.target.closest(".citation"));
    });
    document.addEventListener("focusout", event => scheduleClose(event.target.closest(".citation")));
    document.addEventListener("pointerover", event => {
        if (event.pointerType !== "touch") show(event.target.closest(".citation"));
    });
    document.addEventListener("pointerout", event => {
        const citation = event.target.closest(".citation");
        if (citation && !citation.contains(event.relatedTarget)) scheduleClose(citation);
    });
    document.addEventListener("scroll", event => {
        if (activeCitation && !activeCitation.contains(event.target)) close();
    }, true);
    window.addEventListener("resize", () => close());

    window.movieChat = {
        session: () => sessionStorage.getItem(key),
        storeSession: id => sessionStorage.setItem(key, id),
        clearSession: () => {
            close();
            sessionStorage.removeItem(key);
        },
        scroll: () => {
            const messages = document.querySelector(".messages");
            if (!messages) return;
            messages.scrollTop = messages.scrollHeight;
            // On narrow screens the page scrolls and the composer is fixed; keep the latest message just above it.
            const composer = document.querySelector(".composer");
            const last = messages.lastElementChild;
            if (composer && last && getComputedStyle(composer).position === "fixed") {
                window.scrollBy(0, last.getBoundingClientRect().bottom - composer.getBoundingClientRect().top + 16);
            }
        }
    };
})();
