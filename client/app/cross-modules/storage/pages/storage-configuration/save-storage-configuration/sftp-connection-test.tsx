import { useState } from "react";
import type { UseFormReturn } from "react-hook-form";
import { Button } from "@/components/ui-kits/button/button";
import { cn } from "@/lib/utils";
import { useT } from "@seliseblocks/genesis-os";
import { useTestStorageConnection } from "@blocks-storage/hooks/use-storage-configuration";
import type {
  IStorageConnectionTestResponse,
  StorageConnectionTestStatus,
} from "@blocks-storage/models/storage.model";
import type { StorageConfigurationFormValues } from "./utils";

const CONNECTION_FIELDS = [
  "host",
  "port",
  "userName",
  "password",
  "remoteBasePath",
  "hostKeyFingerprint",
] as const;

const STATUS_TEXT_KEYS: Record<StorageConnectionTestStatus, string> = {
  connected: "SFTP_CONNECTION_TEST.CONNECTED",
  server_not_reached: "SFTP_CONNECTION_TEST.SERVER_NOT_REACHED",
  host_key_refused: "SFTP_CONNECTION_TEST.HOST_KEY_REFUSED",
  login_refused: "SFTP_CONNECTION_TEST.LOGIN_REFUSED",
  folder_not_writable: "SFTP_CONNECTION_TEST.FOLDER_NOT_WRITABLE",
};

type SftpConnectionTestProps = {
  // The form's input type differs from its parsed output, and only the fields above are used.
  form: Pick<UseFormReturn<StorageConfigurationFormValues>, "watch" | "trigger" | "getValues">;
  /** Set when a saved configuration is edited: it is tried with its saved address and login. */
  configurationId?: string;
};

/** Tries the SFTP server without saving. A failed test never blocks saving: the server may not be ready yet. */
export const SftpConnectionTest = ({ form, configurationId }: SftpConnectionTestProps) => {
  const { t } = useT("os.storage");
  const { mutateAsync, isPending } = useTestStorageConnection();
  const [result, setResult] = useState<{
    testedInput: string;
    response: IStorageConnectionTestResponse | null;
  }>();

  // A result is about the values that were tried, so it disappears when one of them changes, also
  // while the test is still running.
  const inputOf = (values: unknown[]) => JSON.stringify([configurationId, ...values]);
  const input = inputOf(form.watch([...CONNECTION_FIELDS]));
  const current = result?.testedInput === input ? result : undefined;

  const onTest = async () => {
    setResult(undefined);
    if (!(await form.trigger([...CONNECTION_FIELDS]))) return;

    const testedInput = inputOf(form.getValues([...CONNECTION_FIELDS]));
    const values = form.getValues();
    const hostKeyFingerprint = values.hostKeyFingerprint.trim();
    try {
      const response = await mutateAsync(
        configurationId
          ? { updateRequest: true, itemId: configurationId, hostKeyFingerprint }
          : {
              updateRequest: false,
              storageStrategy: "SftpStorage",
              host: values.host?.trim() ?? null,
              port: values.port?.trim() ?? null,
              userName: values.userName?.trim() ?? null,
              password: values.password?.trim() ?? null,
              remoteBasePath: values.remoteBasePath?.trim() ?? null,
              hostKeyFingerprint,
            },
      );
      setResult({ testedInput, response });
    } catch {
      setResult({ testedInput, response: null });
    }
  };

  const response = current?.response;
  const message = response?.status
    ? t(STATUS_TEXT_KEYS[response.status])
    : (Object.values(response?.errors ?? {})[0] ?? t("SFTP_CONNECTION_TEST.TEST_FAILED"));
  // Worth comparing with the provider's when nothing checks it yet, or when it is not the expected one.
  const showPresentedKey =
    !!response?.hostKeyFingerprint &&
    (response.status === "host_key_refused" || !form.getValues("hostKeyFingerprint"));

  return (
    <div className="flex flex-col items-start gap-2 text-left text-sm">
      <Button type="button" variant="outline" size="sm" disabled={isPending} onClick={onTest}>
        {isPending ? t("SFTP_CONNECTION_TEST.TESTING") : t("SFTP_CONNECTION_TEST.TEST_CONNECTION")}
      </Button>
      <div role="status" className="flex flex-col gap-1">
        {current && <p className={cn(!response?.isSuccess && "text-destructive")}>{message}</p>}
        {current && showPresentedKey && (
          <p className="break-all text-xs text-muted-foreground">
            {t("SFTP_CONNECTION_TEST.PRESENTED_KEY")} <code>{response.hostKeyFingerprint}</code>
          </p>
        )}
      </div>
    </div>
  );
};
