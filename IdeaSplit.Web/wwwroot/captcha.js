// Cloudflare Turnstile ("are you human") for sign-in, sign-up and password reset. Its script is only loaded when
// the sign-in form is shown, so the rest of the app makes no request to Cloudflare for it.
window.nxtTaskCaptcha = (() => {
    let loading = null;

    function load() {
        if (window.turnstile) return Promise.resolve();
        loading ??= new Promise((resolve, reject) => {
            const script = document.createElement("script");
            script.src = "https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit";
            script.async = true;
            script.onload = () => resolve();
            script.onerror = () => { loading = null; reject(new Error("Turnstile did not load")); };
            document.head.appendChild(script);
        });
        return loading;
    }

    return {
        /** Draws the check in `element`; calls OnCaptchaToken(token) when passed ("" when it expires). Returns its id. */
        async render(element, siteKey, language, dotnet) {
            // The form may have closed meanwhile (signed in, page reloaded); then there is nobody to tell.
            const tell = (method, ...args) => dotnet.invokeMethodAsync(method, ...args).catch(() => {});
            try { await load(); } catch { tell("OnCaptchaError"); return null; }
            if (!element || !element.isConnected) return null;
            element.innerHTML = "";
            return window.turnstile.render(element, {
                sitekey: siteKey,
                language,
                theme: "auto",
                size: "flexible",
                callback: token => tell("OnCaptchaToken", token),
                "expired-callback": () => tell("OnCaptchaToken", ""),
                "error-callback": () => tell("OnCaptchaError")
            });
        },
        /** A token works once: after each attempt the check runs again. */
        reset(id) { if (window.turnstile && id) window.turnstile.reset(id); },
        remove(id) { if (window.turnstile && id) window.turnstile.remove(id); }
    };
})();
