import { projectText } from "@/layouts/project-overview/project-text";
import { PageHeader } from "@/components/page-header/page-header";
import { SectionHeading } from "@/components/section-heading/section-heading";
import { parseAsBoolean, useQueryState } from "nuqs";
import { ReactNode, useEffect, useState } from "react";
import { Pencil, Loader } from "lucide-react";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { Button } from "@/layouts/project-overview/project-button";
import { Card, CardContent, CardHeader } from "@/layouts/project-overview/project-card";
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui-kits/dialog/dialog";
import { Input } from "@/layouts/project-overview/project-input";
import { Label } from "@/components/ui-kits/label/label";
import { Skeleton } from "@/components/ui-kits/skeleton/skeleton";
import { toast } from "@/hooks/use-toast";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormMessage,
} from "@/components/ui-kits/form/form";
import { useGetProjects, useUpdateTenantGroup } from "@/hooks/use-project";
import { useProjectPermissions } from "@/hooks/use-project-access";
import { useProjectStore, useT, tStatic } from "@seliseblocks/genesis-os";
import { formatDate } from "@/lib/utils";
import { EnvironmentsCard, getEnvironmentOrder } from "./environments-card";

const I18N_MODULE = "os.settings";
const SettingsLoading = () => (
  <main className="flex flex-col gap-6 p-6">
    <Skeleton className="h-8 w-40" />
    <Card>
      <CardHeader className="flex flex-row items-center justify-between space-y-0">
        <Skeleton className="h-6 w-40" />
        <Skeleton className="h-10 w-20" />
      </CardHeader>
      <CardContent className="space-y-6">
        <div className="grid grid-cols-1 gap-6 md:grid-cols-2">
          {Array.from({ length: 4 }).map((_, index) => (
            <div key={index} className="min-w-0 space-y-1">
              <Skeleton className="h-4 w-24" />
              <Skeleton className="h-5 w-32" />
            </div>
          ))}
        </div>
      </CardContent>
    </Card>
    <EnvironmentsCard environments={[]} isLoading />
  </main>
);
const InfoField = ({ label, children }: { label: string; children: ReactNode }) => (
  <div className="space-y-1">
    <p className="text-xs text-muted-foreground">{label}</p>
    <div className="break-words text-sm font-medium text-high-emphasis">{children}</div>
  </div>
);
const createProjectNameSchema = () =>
  z.object({
    name: z
      .string()
      .trim()
      .min(1, tStatic(I18N_MODULE, "SETTINGS.NAME_IS_REQUIRED"))
      .min(3, tStatic(I18N_MODULE, "SETTINGS.PROJECT_NAME_MUST_BE_AT"))
      .max(100, tStatic(I18N_MODULE, "SETTINGS.PROJECT_NAME_SHOULD_BE_A")),
  });
type ProjectNameForm = z.infer<ReturnType<typeof createProjectNameSchema>>;
export const SettingsPage = () => {
  const { t } = useT(I18N_MODULE);
  const { selectedProject, selectedTenantGroup, setSelectedProject } = useProjectStore();
  const { data: projectsData, isLoading } = useGetProjects({
    tenantGroupId: selectedTenantGroup ?? "",
    enabled: !!selectedTenantGroup,
  });
  // Ordered like the "Select environments" step: dev → test → stg → … → prod
  const environments = (projectsData?.[0]?.projects ?? [])
    .filter((environment) => !environment.isDisabled)
    .sort((a, b) => getEnvironmentOrder(a.environment) - getEnvironmentOrder(b.environment));
  const project = projectsData?.[0]?.projects?.[0];
  const { mutateAsync: updateTenantGroup, isPending: isUpdating } = useUpdateTenantGroup();

  // Edit opens the rename dialog, which posts Project/UpdateProjectGroup — guarded by
  // settings::rename. Showing it to someone granted only settings::view offers an action the
  // server refuses.
  const { can } = useProjectPermissions(selectedTenantGroup ?? undefined);
  const canRename = can("settings", "rename");
  const [isEditOpen, setIsEditOpen] = useState(false);
  const form = useForm<ProjectNameForm>({
    resolver: zodResolver(createProjectNameSchema()),
    defaultValues: {
      name: "",
    },
  });
  useEffect(() => {
    if (project?.name && isEditOpen) {
      form.reset({ name: project.name });
    }
  }, [project?.name, isEditOpen, form]);
  useEffect(() => {
    if (project && selectedProject?.itemId === project.itemId) {
      if (selectedProject.name !== project.name) {
        setSelectedProject(project);
      }
    }
  }, [project, selectedProject, setSelectedProject]);
  const [editProject, setEditProject] = useQueryState(
    "editProject",
    parseAsBoolean.withDefault(false),
  );
  useEffect(() => {
    if (!editProject || !canRename) return;
    // eslint-disable-next-line react-hooks/set-state-in-effect -- open the rename form requested by a URL command
    setIsEditOpen(true);
    void setEditProject(null);
  }, [editProject, canRename, setEditProject]);
  if (isLoading) return <SettingsLoading />;
  const handleSave = async (values: ProjectNameForm) => {
    if (!project) return;
    try {
      const payload = {
        name: values.name.trim(),
        tenantGroupId: selectedTenantGroup || "",
      };
      const res = await updateTenantGroup(payload);
      if (res.errors) {
        toast({
          variant: "destructive",
          title: t("common:ERROR"),
          description: t("SETTINGS.FAILED_TO_UPDATE_PROJECT_NAME"),
        });
      } else {
        toast({
          variant: "success",
          title: t("common:SUCCESS"),
          description: t("SETTINGS.PROJECT_NAME_UPDATED_SUCCESSFULLY"),
        });
        setIsEditOpen(false);
      }
    } catch {
      toast({
        variant: "destructive",
        title: t("common:ERROR"),
        description: t("SETTINGS.AN_UNEXPECTED_ERROR_OCCURRED"),
      });
    }
  };
  const formattedDate = formatDate(new Date(project?.createdDate || ""));
  return (
    <main className="flex flex-col gap-6 p-6">
      <PageHeader
        title={projectText("UI_PROJECT_SETTINGS")}
        description={projectText("UI_MANAGE_THIS_PROJECT_S_DETAILS_AND_CONFIGURATION")}
        className="mb-0 sm:mb-0"
      />
      <section className="space-y-2">
        <SectionHeading
          title={projectText("UI_GENERAL_INFORMATION")}
          description={projectText("UI_PROJECT_DETAILS_AT_A_GLANCE")}
        />
        <Card className="px-4 py-3">
          <CardContent>
            <div className="grid grid-cols-2 gap-x-6 gap-y-3 lg:grid-cols-[minmax(0,2fr)_repeat(3,minmax(0,1fr))]">
              <InfoField label={projectText("UI_NAME")}>
                {isLoading ? (
                  <Skeleton className="h-5 w-full max-w-40" />
                ) : (
                  <div className="flex min-w-0 items-center gap-1.5">
                    <span className="min-w-0 break-words">{project?.name || "-"}</span>
                    {canRename && project && (
                      <Button
                        size="sm"
                        variant="ghost"
                        className="h-6 w-6 shrink-0 p-0 text-muted-foreground"
                        aria-label={projectText("UI_EDIT_PROJECT_NAME")}
                        title={projectText("UI_EDIT_PROJECT_NAME")}
                        onClick={() => setIsEditOpen(true)}
                      >
                        <Pencil aria-hidden="true" className="h-3.5 w-3.5" />
                      </Button>
                    )}
                  </div>
                )}
              </InfoField>
              <InfoField label={projectText("UI_CREATED_ON")}>
                {isLoading ? <Skeleton className="h-5 w-full max-w-32" /> : formattedDate}
              </InfoField>
              <InfoField label={projectText("UI_ENVIRONMENTS")}>
                {isLoading ? <Skeleton className="h-5 w-8" /> : environments.length || "-"}
              </InfoField>
              <InfoField label={projectText("UI_PLAN")}>{projectText("UI_FREE")}</InfoField>
            </div>
          </CardContent>
        </Card>
      </section>

      <EnvironmentsCard environments={environments} isLoading={isLoading} />
      <Dialog open={isEditOpen} onOpenChange={setIsEditOpen}>
        <DialogContent className="sm:max-w-[425px]">
          <DialogHeader>
            <DialogTitle>{t("SETTINGS.EDIT_PROJECT")}</DialogTitle>
          </DialogHeader>
          <Form {...form}>
            <form onSubmit={form.handleSubmit(handleSave)}>
              <div className="grid gap-4 py-4">
                <div className="grid gap-2">
                  <Label htmlFor="name">{t("SETTINGS.PROJECT_NAME")}</Label>
                  <FormField
                    name="name"
                    control={form.control}
                    render={({ field }) => (
                      <FormItem>
                        <FormControl>
                          <Input
                            {...field}
                            id="name"
                            onChange={(e) => {
                              field.onChange(e);
                              form.trigger("name");
                            }}
                          />
                        </FormControl>
                        <FormMessage />
                      </FormItem>
                    )}
                  />
                </div>
              </div>
              <DialogFooter>
                <Button
                  type="button"
                  variant="outline"
                  onClick={() => setIsEditOpen(false)}
                  disabled={isUpdating}
                >
                  {t("common:CANCEL")}
                </Button>
                <Button type="submit" disabled={isUpdating || !form.formState.isValid}>
                  {isUpdating && <Loader className="mr-2 h-4 w-4 animate-spin" />}
                  {t("common:UPDATE")}
                </Button>
              </DialogFooter>
            </form>
          </Form>
        </DialogContent>
      </Dialog>
    </main>
  );
};
