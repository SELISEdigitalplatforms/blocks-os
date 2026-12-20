import { Banner } from "@/components/ui-kits/banner/banner";
import { Button } from "@/components/ui-kits/button/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui-kits/card/card";
import { Form, FormControl, FormField, FormItem, FormLabel } from "@/components/ui-kits/form/form";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui-kits/select/select";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { toast } from "@/hooks/use-toast";
import { getRuntimeEnv } from "@/lib/runtime-env";
import {
  useGetAiModels,
  useGetAiSettings,
  useSaveAiSettings,
} from "@/modules/localization/hooks/use-language-manager";
import { getHttpErrorMessage } from "@/modules/localization/lib/error";
import { IAiModel, IAiSettings } from "@/modules/localization/models/language";
import { useT } from "@seliseblocks/genesis-os/i18n";
import { useForm, useWatch } from "react-hook-form";

const MODULE = "localization.tools";

/** The select value of the "Default (<name>)" option: no saved model. Radix items cannot use "". */
const DEFAULT_OPTION = "default-model";

interface AiModelForm {
  modelId: string;
}

/** The saved model when it is allowed and offered, otherwise the Default option. */
const savedOption = (settings: IAiSettings | undefined, models: IAiModel[]): string => {
  const modelId = settings?.isAllowed ? settings.modelId : null;
  return modelId && models.some((model) => model.id === modelId) ? modelId : DEFAULT_OPTION;
};

interface AiModelFieldProps {
  models: IAiModel[];
  saved: string;
  defaultName: string;
  loadError: unknown;
  /** The stored model is no longer allowed: saving Default clears it, so Save is enabled without a change. */
  storedNotAllowed: boolean;
  /** The settings are being read again (after a save): Save waits for them. */
  isRefreshing: boolean;
}

/**
 * The Model select and Save. Mounted with the saved choice as its key, so it starts from the saved value and starts
 * again after a save has refreshed it (a value set while the select is closed would not show its label).
 */
const AiModelField = ({
  models,
  saved,
  defaultName,
  loadError,
  storedNotAllowed,
  isRefreshing,
}: AiModelFieldProps) => {
  const { t } = useT(MODULE);
  const { mutateAsync: saveAsync, isPending: isSaving } = useSaveAiSettings();
  const form = useForm<AiModelForm>({ defaultValues: { modelId: saved } });
  const selected = useWatch({ control: form.control, name: "modelId" });

  const onSubmit = async ({ modelId }: AiModelForm) => {
    try {
      const response = await saveAsync({ modelId: modelId === DEFAULT_OPTION ? null : modelId });
      if (response?.isSuccess) {
        toast({
          variant: "success",
          title: t("common:SUCCESS"),
          description: t("CONFIGURE.AI_MODEL_SAVED"),
        });
      } else {
        toast({
          variant: "destructive",
          title: t("common:ERROR"),
          description: getHttpErrorMessage(response),
        });
      }
    } catch (error) {
      // 403 shows the shared "no permission" text, 400 the server's message; the selection is kept.
      toast({
        variant: "destructive",
        title: t("common:ERROR"),
        description: getHttpErrorMessage(error),
      });
    }
  };

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(onSubmit)} className="space-y-4">
        <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
          <FormField
            control={form.control}
            name="modelId"
            render={({ field }) => (
              <FormItem>
                <FormLabel>{t("CONFIGURE.AI_MODEL_LABEL")}</FormLabel>
                <Select value={field.value} onValueChange={field.onChange} disabled={!!loadError}>
                  <FormControl>
                    <SelectTrigger className="w-full">
                      <SelectValue />
                    </SelectTrigger>
                  </FormControl>
                  <SelectContent>
                    <SelectItem value={DEFAULT_OPTION}>
                      {t("CONFIGURE.AI_MODEL_DEFAULT_OPTION", { name: defaultName })}
                    </SelectItem>
                    {models.map((model) => (
                      <SelectItem key={model.id} value={model.id}>
                        {model.name}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
                {!loadError && models.length === 0 && (
                  <p className="text-sm text-medium-emphasis">{t("CONFIGURE.AI_MODELS_EMPTY")}</p>
                )}
              </FormItem>
            )}
          />
        </div>
        <div className="flex justify-end">
          <SaveButton
            disabled={
              !!loadError || isSaving || isRefreshing || (selected === saved && !storedNotAllowed)
            }
          />
        </div>
      </form>
    </Form>
  );
};

/** The Save button, as the Webhooks card's. */
const SaveButton = ({ disabled }: { disabled: boolean }) => {
  const { t } = useT(MODULE);
  return (
    <Button
      type="submit"
      size="sm"
      variant="default"
      className="h-10 bg-primary text-sm text-primary-foreground"
      disabled={disabled}
    >
      {t("CONFIGURE.AI_MODEL_SAVE")}
    </Button>
  );
};

const AiTranslationCardContent = () => {
  const { t } = useT(MODULE);
  const modelsQuery = useGetAiModels();
  const settingsQuery = useGetAiSettings();

  const models = modelsQuery.data ?? [];
  const settings = settingsQuery.data;
  const saved = savedOption(settings, models);
  const isLoading = modelsQuery.isLoading || settingsQuery.isLoading;
  const loadError = modelsQuery.error ?? settingsQuery.error;
  const defaultName =
    models.find((model) => model.isDefault)?.name ?? settings?.defaultModelId ?? "";

  return (
    <Card className="mt-6 rounded-sm border border-border shadow-none">
      <CardHeader>
        <CardTitle>{t("CONFIGURE.AI_TRANSLATION_CARD")}</CardTitle>
      </CardHeader>
      <CardContent>
        {loadError && (
          <Banner variant="destructive" title={t("CONFIGURE.AI_MODELS_LOAD_FAILED")}>
            {getHttpErrorMessage(loadError)}
          </Banner>
        )}
        {settings && !settings.isAllowed && (
          <Banner variant="warning">{t("CONFIGURE.AI_MODEL_NOT_ALLOWED")}</Banner>
        )}
        {isLoading ? (
          <div className="space-y-4">
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <div className="space-y-2" data-testid="ai-model-loading">
                <Skeleton className="h-4 w-32" />
                <Skeleton className="h-10 w-full" />
              </div>
            </div>
            <div className="flex justify-end">
              <SaveButton disabled />
            </div>
          </div>
        ) : (
          <AiModelField
            key={saved}
            models={models}
            saved={saved}
            defaultName={defaultName}
            loadError={loadError}
            storedNotAllowed={!!settings && !settings.isAllowed}
            isRefreshing={settingsQuery.isFetching}
          />
        )}
      </CardContent>
    </Card>
  );
};

/**
 * The project's AI translation model on the Configure page (spec #375 §4). Rendered only while the runtime flag
 * `BLOCKS_LOCALIZATION_AI_MODEL_SELECTION` is exactly "true"; otherwise nothing renders and nothing is requested.
 */
export const AiTranslationCard = () => {
  if (getRuntimeEnv("BLOCKS_LOCALIZATION_AI_MODEL_SELECTION") !== "true") return null;
  return <AiTranslationCardContent />;
};
