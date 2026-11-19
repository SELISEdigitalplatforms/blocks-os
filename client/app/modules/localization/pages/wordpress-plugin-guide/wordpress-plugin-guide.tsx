import { ExternalLink, Puzzle } from "lucide-react";
import { useNavigate } from "react-router";
import { useScopedPath } from "@seliseblocks/genesis-os";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { Button } from "@/components/ui-kits/button/button";
import { Card } from "@/components/ui-kits/card/card";

const MODULE = "localization.tools";

export const WordPressPluginGuide = () => {
  const { t } = useT(MODULE);
  const navigate = useNavigate();
  const scoped = useScopedPath();

  const openIntegrations = () => navigate(scoped("secret-management/integration"));

  return (
    <div className="flex flex-col gap-5">
      <div className="flex items-center gap-3">
        <Puzzle className="h-6 w-6 text-muted-foreground" />
        <div>
          <h1 className="text-2xl font-semibold">{t("WORDPRESS_PLUGIN_GUIDE.TITLE")}</h1>
          <p className="mt-1 text-sm text-muted-foreground">
            {t("WORDPRESS_PLUGIN_GUIDE.SUBTITLE")}
          </p>
        </div>
      </div>

      <Card className="p-4 sm:p-6">
        <p className="text-base leading-7 text-muted-foreground">
          {t("WORDPRESS_PLUGIN_GUIDE.INSTRUCTION")}
        </p>
        <Button className="mt-4" onClick={openIntegrations}>
          <ExternalLink className="mr-2 h-4 w-4" />
          {t("WORDPRESS_PLUGIN_GUIDE.OPEN_INTEGRATIONS")}
        </Button>
      </Card>
    </div>
  );
};
