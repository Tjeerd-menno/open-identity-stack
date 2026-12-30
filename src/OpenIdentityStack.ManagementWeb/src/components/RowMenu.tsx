import { ActionIcon, Menu } from '@mantine/core';
import { useState } from 'react';
import { Icon, type IconName } from './Icon';

export type RowMenuItem =
  | { separator: string }
  | {
      separator?: never;
      label: string;
      icon: IconName;
      onClick?: () => void;
      danger?: boolean;
      disabled?: boolean;
    };

/** The standard per-row overflow ("kebab") menu used across every list table. */
export function RowMenu({ items, label = 'Row actions', subject }: { items: RowMenuItem[]; label?: string; subject?: string }) {
  const [opened, setOpened] = useState(false);
  if (!items.some(item => item.separator === undefined && !item.disabled)) return null;

  return (
    <Menu opened={opened} onChange={setOpened} position="bottom-end" shadow="md" width={196} withinPortal withInitialFocusPlaceholder={false}>
      <Menu.Target>
        <ActionIcon
          aria-label={label}
          color="gray"
          variant="subtle"
          onClick={(event) => event.stopPropagation()}
          onKeyDown={(event) => {
            if (event.key !== 'ArrowDown') return;
            event.preventDefault();
            event.stopPropagation();
            setOpened(true);
          }}
        >
          <Icon name="ellipsis-vertical" size={16} />
        </ActionIcon>
      </Menu.Target>
      <Menu.Dropdown onClick={(event) => event.stopPropagation()}>
        {subject && <Menu.Label hiddenFrom="sm" style={{ overflowWrap: 'anywhere' }}>{subject}</Menu.Label>}
        {items.map(item =>
          item.separator !== undefined ? (
            <Menu.Divider key={`separator-${item.separator}`} />
          ) : (
            <Menu.Item
              key={item.label}
              mih={{ base: 44, sm: 36 }}
              color={item.danger ? 'red' : undefined}
              disabled={item.disabled}
              leftSection={<Icon name={item.icon} size={15} />}
              onClick={(event) => {
                event.stopPropagation();
                item.onClick?.();
              }}
            >
              {item.label}
            </Menu.Item>
          )
        )}
      </Menu.Dropdown>
    </Menu>
  );
}
