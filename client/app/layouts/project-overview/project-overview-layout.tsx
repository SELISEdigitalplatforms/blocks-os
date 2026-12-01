import { ImpersonationChecker, ImpersonationTerminator } from "@seliseblocks/genesis-os/guards";
import type * as React from "react";
import type { LayoutProps } from "@seliseblocks/genesis-os/layouts";
import { ProjectShell } from "./project-shell";

export interface ProjectOverviewLayoutProps extends LayoutProps {
  wrapper?: (content: React.ReactNode) => React.ReactNode;
  children?: React.ReactNode;
}

export function ProjectOverviewLayout({
  children,
  navigationMenus,
  wrapper,
}: ProjectOverviewLayoutProps) {
  const content = <ProjectShell navigationMenus={navigationMenus}>{children}</ProjectShell>;

  return (
    <ImpersonationChecker>
      <ImpersonationTerminator>{wrapper ? wrapper(content) : content}</ImpersonationTerminator>
    </ImpersonationChecker>
  );
}
