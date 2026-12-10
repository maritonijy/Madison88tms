(() => {
    document.querySelectorAll("[data-password-toggle]").forEach(button => {
        button.addEventListener("click", () => {
            const input = document.getElementById(button.dataset.passwordToggle);
            if (!input) return;

            const showing = input.type === "password";
            input.type = showing ? "text" : "password";
            button.textContent = showing ? "Hide" : "Show";
            button.setAttribute("aria-label", showing ? "Hide password" : "Show password");
            button.setAttribute("aria-pressed", String(showing));
        });
    });

    let validateRegistrationPasswords = () => true;
    let registrationConfirmPassword;
    const registrationForm = document.querySelector("[data-registration-form]");
    if (registrationForm) {
        const password = registrationForm.querySelector("#Password");
        const confirmPassword = registrationForm.querySelector("#ConfirmPassword");
        const confirmPasswordError = registrationForm.querySelector('[data-valmsg-for="ConfirmPassword"]');

        if (password && confirmPassword && confirmPasswordError) {
            validateRegistrationPasswords = showRequiredMessage => {
                const passwordIsMissing = password.value.length === 0;
                const confirmationIsMissing = confirmPassword.value.length === 0;
                const doesNotMatch = confirmPassword.value.length > 0
                    && password.value !== confirmPassword.value;

                confirmPasswordError.textContent = doesNotMatch
                    ? "The password and confirmation password do not match."
                    : showRequiredMessage && (passwordIsMissing || confirmationIsMissing)
                        ? "Enter and confirm your password before requesting a verification code."
                        : "";

                if (doesNotMatch || (showRequiredMessage && (passwordIsMissing || confirmationIsMissing))) {
                    confirmPassword.setAttribute("aria-invalid", "true");
                } else {
                    confirmPassword.removeAttribute("aria-invalid");
                }

                return !passwordIsMissing && !confirmationIsMissing && !doesNotMatch;
            };
            registrationConfirmPassword = confirmPassword;

            password.addEventListener("input", () => validateRegistrationPasswords(false));
            confirmPassword.addEventListener("input", () => validateRegistrationPasswords(false));
        }
    }

    const form = document.querySelector("[data-registration-form]");
    const sendButton = document.querySelector("[data-send-code]");
    const status = document.querySelector("[data-code-status]");
    if (!form) return;

    const email = form.querySelector('input[type="email"]');
    const emailError = form.querySelector("[data-email-error]");
    if (!email || !emailError) return;

    let emailCheckSequence = 0;
    email.addEventListener("input", () => {
        emailCheckSequence++;
        emailError.textContent = "";
        email.removeAttribute("aria-invalid");
    });
    email.addEventListener("blur", async () => {
        if (!email.value.trim() || !email.validity.valid) return;

        const sequence = ++emailCheckSequence;
        const checkedEmail = email.value.trim();
        const token = form.querySelector('input[name="__RequestVerificationToken"]')?.value;
        if (!token) return;

        try {
            const response = await fetch(form.dataset.checkEmailUrl, {
                method: "POST",
                headers: {
                    "Content-Type": "application/x-www-form-urlencoded",
                    "RequestVerificationToken": token
                },
                body: new URLSearchParams({ Email: checkedEmail })
            });
            const contentType = response.headers.get("content-type") || "";
            const result = contentType.includes("application/json")
                ? await response.json()
                : { message: "The server returned an unexpected response while sending the verification email." };
            if (sequence !== emailCheckSequence || email.value.trim().toLowerCase() !== checkedEmail.toLowerCase()) return;
            if (response.ok && result.exists) {
                emailError.textContent = result.message;
                email.setAttribute("aria-invalid", "true");
            } else if (!response.ok) {
                emailError.textContent = result.message || "Could not check this email right now. Please try again.";
            }
        } catch {
            if (sequence === emailCheckSequence)
                emailError.textContent = "Could not check this email right now. Please try again.";
        }
    });

    if (!sendButton || !status) return;

    let cooldownTimer;
    sendButton.addEventListener("click", async () => {
        if (!validateRegistrationPasswords(true)) {
            registrationConfirmPassword?.focus({ preventScroll: true });
            return;
        }

        if (!email.reportValidity()) {
            email.focus({ preventScroll: true });
            return;
        }

        window.buttonFeedback?.start(sendButton);
        sendButton.disabled = true;
        sendButton.textContent = "Sending...";
        status.hidden = true;
        status.className = "auth-status";

        try {
            const token = form.querySelector('input[name="__RequestVerificationToken"]').value;
            const response = await fetch(form.dataset.sendCodeUrl, {
                method: "POST",
                headers: {
                    "Content-Type": "application/x-www-form-urlencoded",
                    "RequestVerificationToken": token
                },
                body: new URLSearchParams({ Email: email.value })
            });
            const result = await response.json();
            const smtpStatus = result.smtpStatus ? ` (SMTP status: ${result.smtpStatus})` : "";
            status.textContent = (result.message || "The verification email could not be sent.") + smtpStatus;
            status.classList.add(response.ok ? "auth-status-success" : "auth-status-error");
            status.hidden = false;
            window.buttonFeedback?.stop(sendButton);

            if (response.ok || response.status === 429) {
                startCooldown(result.retryAfterSeconds || 60);
            } else {
                sendButton.disabled = false;
                sendButton.textContent = "Send OTP";
            }
        } catch {
            status.textContent = "The verification email could not be sent. Check your connection and try again.";
            status.classList.add("auth-status-error");
            status.hidden = false;
            window.buttonFeedback?.stop(sendButton);
            sendButton.disabled = false;
            sendButton.textContent = "Send OTP";
        }
    });

    function startCooldown(seconds) {
        let remaining = seconds;
        sendButton.textContent = `Resend OTP in ${remaining}s`;
        cooldownTimer = window.setInterval(() => {
            remaining--;
            if (remaining <= 0) {
                window.clearInterval(cooldownTimer);
                sendButton.disabled = false;
                sendButton.textContent = "Resend OTP";
            } else {
                sendButton.textContent = `Resend OTP in ${remaining}s`;
            }
        }, 1000);
    }
})();
