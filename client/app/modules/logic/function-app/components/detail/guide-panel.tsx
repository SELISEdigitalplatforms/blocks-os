import { useT } from "@seliseblocks/genesis-os";
import { Accordion, AccordionContent, AccordionItem, AccordionTrigger } from "@/components/ui-kits/accordion/accordion";
import { Card, CardContent } from "@/components/ui-kits/card/card";
import { FUNCTION_APP_MODULE } from "@/modules/logic/function-app/constants/function-app.constant";
import { withCode } from "@/modules/logic/function-app/utils/rich";

/** Each section: a title, sentences (with `<0>code</0>` parts) and an optional snippet. */
const SECTIONS = [
  {
    id: "handler",
    lines: ["GUIDE.HANDLER_1", "GUIDE.HANDLER_2", "GUIDE.HANDLER_3", "GUIDE.HANDLER_4"],
    code: "export default async function handler(input: FnInput, ctx: FnContext) {\n  return { ok: true };\n}",
  },
  { id: "config", lines: ["GUIDE.CONFIG_1", "GUIDE.CONFIG_2"], code: 'const key = await ctx.secret("PAYMENT_API_KEY");' },
  { id: "blocks", lines: ["GUIDE.BLOCKS_1"], code: 'const items = await ctx.blocks.data.find("orders", {});' },
  { id: "api", lines: ["GUIDE.API_1", "GUIDE.API_2"], code: "return { status: 201, headers: { location: \"/orders/1\" }, body: { id: 1 } };" },
  { id: "streaming", lines: ["GUIDE.STREAMING_1"] },
  { id: "webhooks", lines: ["GUIDE.WEBHOOKS_1"] },
  { id: "middleware", lines: ["GUIDE.MIDDLEWARE_1", "GUIDE.MIDDLEWARE_2"] },
  { id: "limits", lines: ["GUIDE.LIMITS_1"] },
  { id: "debugging", lines: ["GUIDE.DEBUGGING_1"], code: 'ctx.log.info("order created", { id });' },
] as const;

const TITLE_KEY: Record<(typeof SECTIONS)[number]["id"], string> = {
  handler: "GUIDE.HANDLER",
  config: "GUIDE.CONFIG",
  blocks: "GUIDE.BLOCKS",
  api: "GUIDE.API",
  streaming: "GUIDE.STREAMING",
  webhooks: "GUIDE.WEBHOOKS",
  middleware: "GUIDE.MIDDLEWARE",
  limits: "GUIDE.LIMITS",
  debugging: "GUIDE.DEBUGGING",
};

/** How to write a function for the tenant app, beside the editor. */
export const GuidePanel = () => {
  const { t } = useT(FUNCTION_APP_MODULE);
  return (
    <Card>
      <CardContent className="p-2">
        <Accordion type="single" collapsible defaultValue="handler">
          {SECTIONS.map((section) => (
            <AccordionItem key={section.id} value={section.id}>
              <AccordionTrigger className="px-2 text-sm">{t(TITLE_KEY[section.id])}</AccordionTrigger>
              <AccordionContent className="flex flex-col gap-2 px-2">
                {section.lines.map((key) => (
                  <p key={key} className="text-xs leading-relaxed text-medium-emphasis">
                    {withCode(t(key))}
                  </p>
                ))}
                {"code" in section && (
                  <pre className="overflow-x-auto rounded-md bg-surface-app p-2 font-mono text-[11px] leading-relaxed">{section.code}</pre>
                )}
              </AccordionContent>
            </AccordionItem>
          ))}
        </Accordion>
      </CardContent>
    </Card>
  );
};
