import { fireEvent, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import passkeyScript from '../../../OpenIdentityStack.Api/wwwroot/passkeys.js?raw';

afterEach(() => {
  vi.unstubAllGlobals();
  document.body.replaceChildren();
});

it('cancels the pending challenge without submitting a credential when the browser prompt closes', async () => {
  document.body.innerHTML = `
    <form data-passkey="/Account/Passkeys/Options" data-cancel="/Account/Passkeys/Cancel">
      <input type="hidden" name="__RequestVerificationToken" value="csrf" />
      <button>Sign in</button><p role="status"></p>
    </form>`;
  const form = document.querySelector('form')!;
  const submit = vi.spyOn(form, 'submit').mockImplementation(() => {});
  const fetchRequest = vi.fn().mockResolvedValue({ ok: true, json: async () => ({}) });
  vi.stubGlobal('fetch', fetchRequest);
  vi.stubGlobal('PublicKeyCredential', class {
    static parseRequestOptionsFromJSON = vi.fn();
    toJSON() { return {}; }
  });
  const get = vi.fn().mockRejectedValue(new DOMException('Cancelled', 'NotAllowedError'));
  vi.stubGlobal('navigator', { credentials: { get } });
  // Load the shipped issuer script against the same fields as the sign-in form.
  new Function(passkeyScript)();
  fireEvent.submit(form);
  await waitFor(() => expect(form.querySelector('[role=status]')).toHaveTextContent('cancelled'));
  expect(fetchRequest.mock.calls.map(([url]) => url)).toEqual([
    '/Account/Passkeys/Options', '/Account/Passkeys/Cancel',
  ]);
  expect(fetchRequest.mock.calls[1][1].body.get('__RequestVerificationToken')).toBe('csrf');
  expect(submit).not.toHaveBeenCalled();
  expect(form.querySelector('button')).toBeEnabled();
});
