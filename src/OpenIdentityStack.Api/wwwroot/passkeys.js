for (const form of document.querySelectorAll('form[data-passkey]')) {
  const button = form.querySelector('button');
  const status = form.querySelector('[role=status]');
  const invitation = form.dataset.creationOptions;
  const enrolling = !!invitation || !!form.elements.register;
  const password = form.elements.password;
  const unsupported = 'Use a browser and device that support passkeys.';
  const retry = enrolling ? 'Try again or use another device.' : 'Try again or use a backup passkey.';
  const activation = invitation && new AbortController();
  if (activation && form.dataset.remainingMs) {
    // Measure from the response so the user's wall clock need not match the issuer's.
    const start = performance.getEntriesByType('navigation')[0]?.responseStart ?? performance.now();
    const deadline = start + Number(form.dataset.remainingMs);
    const timer = form.querySelector('[role=timer]');
    function updateDeadline() {
      const remaining = deadline - performance.now();
      if (remaining > 30000) {
        const seconds = Math.ceil(remaining / 1000);
        timer.textContent = Math.floor(seconds / 60) + ' min ' + (seconds % 60) + ' sec left.';
        setTimeout(updateDeadline, remaining - (seconds - 1) * 1000);
        return;
      }
      if (remaining > 0) {
        timer.textContent = '';
        form.querySelector('[aria-live=polite]').textContent = '30 seconds or less left.';
        setTimeout(updateDeadline, remaining);
        return;
      }
      activation.abort();
      button.disabled = true;
      status.textContent = 'Setup expired. Reopen the link in your invitation email to start again.';
      if (form.contains(document.activeElement)) status.focus();
      form.querySelector('fieldset').hidden = true;
    }
    setTimeout(updateDeadline, 0);
  }
  const parse = enrolling ? 'parseCreationOptionsFromJSON' : 'parseRequestOptionsFromJSON';
  if (!window.PublicKeyCredential?.[parse] || !PublicKeyCredential.prototype.toJSON ||
      !navigator.credentials?.[enrolling ? 'create' : 'get']) {
    button.disabled = true;
    status.textContent = unsupported;
  }
  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (button.disabled) return;
    button.disabled = true;
    const confirm = form.querySelector('[data-confirm-passkey]');
    if (confirm) confirm.hidden = true;
    status.textContent = 'Follow the prompt on your device.';
    let pending = false;
    try {
      let options;
      if (invitation) {
        options = JSON.parse(invitation);
      } else {
        const response = await fetch(form.dataset.passkey, { method: 'POST', body: new FormData(form), redirect: 'error' });
        if (password) password.value = '';
        if (!response.ok) {
          if (enrolling && response.status === 400) {
            status.textContent = password ? 'Check your current password or confirm with a passkey.' :
              'Confirm your identity again with an existing passkey, then add the new one.';
            if (confirm) confirm.hidden = false;
          } else {
            status.textContent = 'Passkeys are unavailable right now. Try again later.';
          }
          return;
        }
        pending = true;
        options = await response.json();
      }
      const publicKey = PublicKeyCredential[parse](options);
      const result = enrolling ? await navigator.credentials.create({ publicKey, signal: activation?.signal }) : await navigator.credentials.get({ publicKey });
      if (activation?.signal.aborted) return;
      const credential = document.createElement('input');
      credential.type = 'hidden';
      credential.name = 'credential';
      credential.value = JSON.stringify(result.toJSON());
      form.append(credential);
      form.submit();
    } catch (error) {
      if (pending) {
        const cancellation = new FormData();
        cancellation.set('__RequestVerificationToken', form.elements.__RequestVerificationToken.value);
        await fetch(form.dataset.cancel, { method: 'POST', body: cancellation, redirect: 'error' }).catch(() => {});
      }
      if (activation?.signal.aborted) return;
      if (!pending && !invitation) {
        status.textContent = 'Could not reach the sign-in service. Check your connection and try again.';
      } else if (error.name === 'NotSupportedError') {
        status.textContent = unsupported;
      } else if (error.name === 'AbortError' || error.name === 'NotAllowedError') {
        status.textContent = 'The passkey request was cancelled or timed out. ' + retry;
      } else {
        status.textContent = 'Could not complete the passkey request. ' + retry;
      }
    } finally {
      if (!activation?.signal.aborted) button.disabled = false;
    }
  });
}
