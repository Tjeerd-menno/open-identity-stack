for (const form of document.querySelectorAll('form[data-passkey]')) {
  const button = form.querySelector('button');
  const status = form.querySelector('[role=status]');
  const invitation = form.dataset.creationOptions;
  const enrolling = !!invitation || !!form.elements.register;
  const parse = enrolling ? 'parseCreationOptionsFromJSON' : 'parseRequestOptionsFromJSON';
  if (!window.PublicKeyCredential?.[parse] || !PublicKeyCredential.prototype.toJSON) {
    button.disabled = true;
    status.textContent = invitation ? 'Use a browser with passkey support to activate this account.' :
      'Use a browser with passkey support or sign in with your password.';
  }
  form.addEventListener('submit', async event => {
    event.preventDefault();
    button.disabled = true;
    status.textContent = 'Follow the prompt on your device.';
    let pending = false;
    try {
      let options;
      if (invitation) {
        options = JSON.parse(invitation);
      } else {
        const response = await fetch(form.dataset.passkey, { method: 'POST', body: new FormData(form), redirect: 'error' });
        if (form.elements.password) form.elements.password.value = '';
        if (!response.ok) {
          status.textContent = enrolling ? 'Check your password and try again.' : 'Passkey sign-in is unavailable. Try again later.';
          return;
        }
        pending = true;
        options = await response.json();
      }
      const publicKey = PublicKeyCredential[parse](options);
      const result = enrolling ? await navigator.credentials.create({ publicKey }) : await navigator.credentials.get({ publicKey });
      const credential = document.createElement('input');
      credential.type = 'hidden';
      credential.name = 'credential';
      credential.value = JSON.stringify(result.toJSON());
      form.append(credential);
      form.submit();
    } catch {
      if (pending) {
        const cancellation = new FormData();
        cancellation.set('__RequestVerificationToken', form.elements.__RequestVerificationToken.value);
        await fetch(form.dataset.cancel, { method: 'POST', body: cancellation, redirect: 'error' }).catch(() => {});
      }
      status.textContent = 'The passkey request was cancelled or could not be completed. Try again.';
    } finally {
      button.disabled = false;
    }
  });
}
