import { Drawer as MantineDrawer, Modal as MantineModal, type DrawerProps, type ModalProps } from '@mantine/core';
import { useContext, useLayoutEffect, type ReactNode } from 'react';
import { ApprovalContext } from './approval-context';

function ApprovalBody({ children, opened }: { children: ReactNode; opened: boolean }) {
  const { register, controls } = useContext(ApprovalContext) ?? {};
  useLayoutEffect(() => {
    if (opened) return register?.();
  }, [opened, register]);

  return <>
    <fieldset disabled={!!controls} style={{ border: 0, margin: 0, padding: 0, minWidth: 0 }}>{children}</fieldset>
    {controls}
  </>;
}

export function Modal({ children, ...props }: ModalProps) {
  return <MantineModal {...props}><ApprovalBody opened={props.opened}>{children}</ApprovalBody></MantineModal>;
}

export function Drawer({ children, ...props }: DrawerProps) {
  return <MantineDrawer {...props}><ApprovalBody opened={props.opened}>{children}</ApprovalBody></MantineDrawer>;
}
