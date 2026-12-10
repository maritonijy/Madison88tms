(() => {
    const form = document.getElementById("forgot-password-form");
    const status = document.getElementById("password-recovery-status");
    const otpSection = document.getElementById("password-reset-otp-section");
    const email = form?.querySelector('input[type="email"]');
    const code = document.getElementById("reset-otp-code");
    const sendButton = document.getElementById("send-password-reset-otp");
    const verifyButton = document.getElementById("verify-password-reset-otp");
    if (!form || !status || !otpSection || !email || !code || !sendButton || !verifyButton) return;

    let emailAtCodeRequest = "";
    let cooldownTimer;

    email.addEventListener("input", () => {
        if (emailAtCodeRequest && email.value.trim().toLowerCase() !== emailAtCodeRequest) {
            emailAtCodeRequest = "";
            window.clearInterval(cooldownTimer);
            otpSection.hidden = true;
            code.value = "";
            sendButton.disabled = false;
            sendButton.textContent = "Send OTP";
            verifyButton.disabled = true;
            showStatus("Email changed. Request a new OTP for this address.", false);
        }
    });

    code.addEventListener("input", () => {
        code.value = code.value.replace(/\D/g, "").slice(0, 6);
        verifyButton.disabled = code.value.length !== 6 || !emailAtCodeRequest;
    });

    sendButton.addEventListener("click", () => sendOtp(sendButton));
    verifyButton.addEventListener("click", verifyOtp);
    form.addEventListener("submit", event => {
        event.preventDefault();
        void sendOtp(sendButton);
    });

    async function sendOtp(button) {
        if (button.disabled) return;
        if (!email.reportValidity()) {
            email.focus({ preventScroll: true });
            return;
        }

        window.buttonFeedback?.start(button);
        button.disabled = true;
        hideStatus();
        try {
            const response = await post(form.dataset.sendUrl, { Email: email.value.trim() });
            const result = await readResult(response);
            if (!response.ok) {
                if (response.status === 429) {
                    showStatus("Too many requests. Please wait before requesting another OTP.", false);
                    startCooldown(Number(result.retryAfterSeconds) || 60);
                } else {
                    const smtpStatus = result.smtpStatus ? ` (SMTP status: ${result.smtpStatus})` : "";
                    showStatus((result.message || "The OTP could not be sent. Try again later.") + smtpStatus, false);
                    button.disabled = false;
                }
                return;
            }

            emailAtCodeRequest = email.value.trim().toLowerCase();
            otpSection.hidden = false;
            code.value = "";
            verifyButton.disabled = true;
            code.focus({ preventScroll: true });
            showStatus(result.message || "Email sent. Check your inbox for your password reset code.", true);
            startCooldown(Number(result.retryAfterSeconds) || 60);
        } catch {
            showStatus("Could not connect to the password recovery service. Check your connection and try again.", false);
            button.disabled = false;
        } finally {
            window.buttonFeedback?.stop(button);
        }
    }

    async function verifyOtp() {
        if (verifyButton.disabled) return;
        if (!email.reportValidity() || !code.reportValidity()) return;
        if (email.value.trim().toLowerCase() !== emailAtCodeRequest) {
            showStatus("Email changed. Request a new OTP for this address.", false);
            return;
        }

        window.buttonFeedback?.start(verifyButton);
        verifyButton.disabled = true;
        hideStatus();
        try {
            const response = await post(form.dataset.verifyUrl, {
                Email: email.value.trim(),
                Code: code.value
            });
            const result = await readResult(response);
            if (!response.ok) {
                showStatus(result.message || "The OTP could not be verified. Check it and try again.", false);
                verifyButton.disabled = code.value.length !== 6;
                return;
            }
            if (!result.redirectUrl) {
                showStatus("Verification succeeded but the reset page could not be opened. Please try again.", false);
                verifyButton.disabled = false;
                return;
            }
            window.location.assign(result.redirectUrl);
        } catch {
            showStatus("Could not connect to the verification service. Check your connection and try again.", false);
            verifyButton.disabled = code.value.length !== 6;
        } finally {
            window.buttonFeedback?.stop(verifyButton);
        }
    }

    async function post(url, values) {
        if (!url) throw new Error("Password recovery is not configured correctly.");
        const token = form.querySelector('input[name="__RequestVerificationToken"]')?.value;
        if (!token) throw new Error("The security token is missing. Refresh the page and try again.");
        const body = new URLSearchParams({ ...values, __RequestVerificationToken: token });
        return fetch(url, {
            method: "POST",
            headers: {
                Accept: "application/json",
                "Content-Type": "application/x-www-form-urlencoded",
                RequestVerificationToken: token
            },
            body
        });
    }

    async function readResult(response) {
        try {
            return await response.json();
        } catch {
            return {};
        }
    }

    function startCooldown(seconds) {
        window.clearInterval(cooldownTimer);
        sendButton.disabled = true;
        let remaining = seconds;
        sendButton.textContent = `Resend OTP in ${remaining}s`;
        cooldownTimer = window.setInterval(() => {
            remaining--;
            if (remaining <= 0) {
                window.clearInterval(cooldownTimer);
                sendButton.disabled = false;
                sendButton.textContent = "Resend OTP";
                return;
            }
            sendButton.textContent = `Resend OTP in ${remaining}s`;
        }, 1000);
    }

    function hideStatus() {
        status.hidden = true;
        status.textContent = "";
    }

    function showStatus(message, success) {
        status.textContent = message;
        status.className = success ? "auth-notice auth-notice-success" : "auth-notice auth-notice-error";
        status.setAttribute("role", success ? "status" : "alert");
        status.hidden = false;
    }
})();
