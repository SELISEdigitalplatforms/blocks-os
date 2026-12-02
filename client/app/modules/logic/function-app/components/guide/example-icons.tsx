import { Clock, Globe, Layers, Radio, ShieldCheck, Zap, type LucideIcon } from "lucide-react";
import type { ExampleCategory } from "@/modules/logic/function-app/constants/guide-examples";

const ICONS: Readonly<Record<ExampleCategory, LucideIcon>> = {
  web: Globe,
  schedule: Clock,
  event: Zap,
  queue: Layers,
  websocket: Radio,
  middleware: ShieldCheck,
};

/** The icon of an example's category. */
export const ExampleIcon = ({ category, className }: Readonly<{ category: ExampleCategory; className?: string }>) => {
  const Icon = ICONS[category];
  return <Icon className={className} aria-hidden="true" />;
};
