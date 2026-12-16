import { useMutation } from "@tanstack/react-query";
import type {
  TransferApplyRequest,
  TransferImportPreview,
  TransferStoredFile,
} from "@/components/data-transfer/transfer-import";

/** The calls of one area's import, as `createTransferImportApi` makes them. */
export type TransferImportApi<TItem, TStarted> = {
  upload: (file: File) => Promise<TransferStoredFile>;
  preview: (file: TransferStoredFile) => Promise<TransferImportPreview<TItem>>;
  apply: (request: TransferApplyRequest) => Promise<TStarted>;
};

/**
 * The import steps of a dialog: `read` puts the picked file in project storage, `preview` previews the stored file
 * (again after a retry, or when apply answered "review again"), `apply` queues the job.
 */
export const useTransferImport = <TItem, TStarted>(
  api: TransferImportApi<TItem, TStarted>,
  onApplied?: () => void,
) => {
  const read = useMutation({ mutationFn: (file: File) => api.upload(file) });
  const preview = useMutation({ mutationFn: (file: TransferStoredFile) => api.preview(file) });
  const apply = useMutation({
    mutationFn: (request: TransferApplyRequest) => api.apply(request),
    onSuccess: () => onApplied?.(),
  });
  return { read, preview, apply };
};
