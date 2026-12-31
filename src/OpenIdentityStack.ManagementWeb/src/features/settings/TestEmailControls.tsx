import { Button, Flex, Select, Text } from '@mantine/core';

type Props = {
  recipients: string[];
  address: string | null;
  onChange: (address: string | null) => void;
  onSend: () => void;
  disabled: boolean;
  sending: boolean;
  canSend?: boolean;
};

export function TestEmailControls({ recipients, address, onChange, onSend, disabled, sending, canSend = true }: Props) {
  return <Flex direction={{ base: 'column', sm: 'row' }} align={{ sm: 'end' }} gap="sm">
    <Select label="Test recipient" flex={{ sm: 1 }} miw={0} value={address} onChange={onChange}
      data={recipients} disabled={disabled} allowDeselect={false} />
    {address && <Text hiddenFrom="sm" size="sm" style={{ overflowWrap: 'anywhere' }}>Send to {address}</Text>}
    <Button variant="light" onClick={onSend} loading={sending} disabled={disabled || !address || !canSend}>
      Send test email
    </Button>
  </Flex>;
}
