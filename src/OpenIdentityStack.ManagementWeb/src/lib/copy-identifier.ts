import { notifications } from '@mantine/notifications';

export async function copyIdentifier(label: string, value: string) {
  try {
    await navigator.clipboard.writeText(value);
    notifications.show({ message: `${label} copied`, color: 'gray' });
  } catch {
    notifications.show({ title: `Copy ${label} manually`, message: value, autoClose: false, color: 'orange' });
  }
}
