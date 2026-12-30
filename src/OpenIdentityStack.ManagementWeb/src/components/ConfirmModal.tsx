import { Modal } from '@/components/Modal';
import { Button, Group, Text, ThemeIcon } from '@mantine/core';
import { Icon } from './Icon';

export function ConfirmModal({
  opened,
  title,
  message,
  confirmLabel = 'Confirm',
  danger = true,
  loading = false,
  disabled = false,
  onConfirm,
  onClose,
}: {
  opened: boolean;
  title: string;
  message: string;
  confirmLabel?: string;
  danger?: boolean;
  loading?: boolean;
  disabled?: boolean;
  onConfirm: () => void;
  onClose: () => void;
}) {
  return (
    <Modal opened={opened} onClose={onClose} withCloseButton={false} centered size={440}
      title={<Group component="span" gap="sm" wrap="nowrap" fw={700}>
        <ThemeIcon component="span" color={danger ? 'red' : 'orange'} radius="md" size={32} variant="light">
          <Icon name="triangle-alert" size={18} />
        </ThemeIcon>
        {title}
      </Group>}>
      <Text size="sm" style={{ overflowWrap: 'anywhere' }}>{message}</Text>
      <Group justify="flex-end" gap="sm" mt="lg">
        <Button variant="default" onClick={onClose} disabled={loading}>
          Cancel
        </Button>
        <Button color={danger ? 'red' : undefined} loading={loading} disabled={disabled} onClick={onConfirm}>
          {confirmLabel}
        </Button>
      </Group>
    </Modal>
  );
}
