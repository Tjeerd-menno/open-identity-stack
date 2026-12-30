import { notifications } from '@mantine/notifications';
import { afterEach, expect, it, vi } from 'vitest';
import { copyIdentifier } from './copy-identifier';

afterEach(() => vi.unstubAllGlobals());

it('offers a manual copy when clipboard permission is denied', async () => {
  vi.stubGlobal('navigator', { clipboard: { writeText: vi.fn().mockRejectedValue(new Error('Denied')) } });
  const show = vi.spyOn(notifications, 'show').mockReturnValue('notice');
  await copyIdentifier('Session ID', 'session-1');
  expect(show).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ message: 'session-1', autoClose: false }));
});
