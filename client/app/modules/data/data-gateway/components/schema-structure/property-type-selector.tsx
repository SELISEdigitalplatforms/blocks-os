import { Button } from "@/components/ui-kits/button/button";
import {
  Command,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "@/components/ui-kits/command/command";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui-kits/popover/popover";
import { cn } from "@/lib/utils";
import { PROPERTY_FIELD_CLASS } from "@/modules/data/data-gateway/components/schema-structure/property-field-styles";
import { Check, ChevronsUpDown } from "lucide-react";
import { typeOptions } from "@/modules/data/data-gateway/constants/input-restrictions";
import { ISchemaDetails } from "@/modules/data/data-gateway/models/data-service";
import { useT } from "@seliseblocks/genesis-os/i18n";

interface PropertyTypeSelectorProps {
  index: number;
  value: string;
  isOpen: boolean;
  onOpenChange: (open: boolean) => void;
  onSelect: (type: string) => void;
  isReadOnly: boolean;
  isEditMode: boolean;
  schemaItems: ISchemaDetails[];
  onSearchChange: (value: string) => void;
  searchText: string;
  isMobile?: boolean;
  /** When true, applies colorful styling to highlight child schema types */
  isChildType?: boolean;
}

export function PropertyTypeSelector({
  value,
  isOpen,
  onOpenChange,
  onSelect,
  isReadOnly,
  isEditMode,
  schemaItems,
  onSearchChange,
  searchText,
  isMobile = false,
  isChildType = false,
}: PropertyTypeSelectorProps) {
  const { t } = useT("data.gateway.schema");
  const childTypeStyles = isChildType
    ? "border-primary/50 bg-primary/5 text-primary font-medium"
    : "";

  if (!isEditMode) {
    const typeLabel = value || t("PROPERTY_TYPE_SELECTOR.SELECT_TYPE");
    return (
      <div
        title={typeLabel}
        className={cn(
          "flex h-9 w-full min-w-0 items-center rounded-md border px-3 text-sm",
          "bg-background text-foreground",
          childTypeStyles,
        )}
      >
        <span className="block w-full truncate">{typeLabel}</span>
      </div>
    );
  }

  const typeLabel = value || t("PROPERTY_TYPE_SELECTOR.SELECT_TYPE");
  return (
    <Popover open={isOpen} onOpenChange={onOpenChange}>
      <PopoverTrigger asChild>
        <Button
          type="button"
          variant="outline"
          role="combobox"
          aria-expanded={isOpen}
          title={typeLabel}
          className={cn(
            "h-9 w-full min-w-0 justify-between rounded-md text-left font-normal hover:bg-transparent",
            PROPERTY_FIELD_CLASS,
            isReadOnly && "cursor-not-allowed bg-muted",
            isChildType && !isReadOnly && "border-primary/50 bg-primary/5 text-primary",
          )}
          disabled={isReadOnly}
        >
          <span className="truncate">{typeLabel}</span>
          <ChevronsUpDown
            className={cn("ml-2 h-4 w-4 shrink-0", isChildType ? "text-primary opacity-70" : "opacity-50")}
          />
        </Button>
      </PopoverTrigger>
      <PopoverContent
        className={cn(
          "p-0",
          isMobile
            ? "w-[calc(100vw-2rem)] sm:w-[220px]"
            : // Exactly as wide as the Type field it opens from. `min-w-0` lifts the shared
              // popover's own 18rem floor, which would otherwise win over this width.
              "w-(--radix-popover-trigger-width) min-w-0",
        )}
        align="start"
      >
        {/* A compact list: the default row, heading and search sizes are tuned for a
            full-width menu and read as oversized in a narrow table cell. */}
        <Command className="**:[[cmdk-group-heading]]:px-2 **:[[cmdk-group-heading]]:py-1 **:[[cmdk-group-heading]]:text-[11px] **:[[cmdk-input-wrapper]]:px-2 [&_[cmdk-input-wrapper]_svg]:h-3.5 [&_[cmdk-input-wrapper]_svg]:w-3.5 **:[[cmdk-input]]:h-8 **:[[cmdk-input]]:py-1 **:[[cmdk-input]]:text-[13px] **:[[cmdk-item]]:px-2 **:[[cmdk-item]]:py-1 **:[[cmdk-item]]:text-[13px]">
          <CommandInput placeholder={t("PROPERTY_TYPE_SELECTOR.SEARCH")} onValueChange={onSearchChange} />
          <CommandList className="max-h-[240px]">
            <CommandEmpty>{t("PROPERTY_TYPE_SELECTOR.NO_TYPE_FOUND")}</CommandEmpty>
            <CommandGroup heading={t("PROPERTY_TYPE_SELECTOR.PRIMITIVE_TYPES")}>
              {typeOptions
                .filter((type) => type.toLowerCase().includes(searchText.toLowerCase()))
                .map((type) => (
                  <CommandItem key={type} value={type} onSelect={() => onSelect(type)}>
                    <Check
                      className={cn("mr-1.5 h-3.5 w-3.5", value === type ? "opacity-100" : "opacity-0")}
                    />
                    <span className="truncate" title={type}>
                      {type}
                    </span>
                  </CommandItem>
                ))}
            </CommandGroup>

            {schemaItems.length > 0 && (
              <CommandGroup heading={t("PROPERTY_TYPE_SELECTOR.CHILD_TYPES")}>
                {schemaItems.map((item) => (
                  <CommandItem
                    key={item.schemaName}
                    value={item.schemaName}
                    onSelect={() => onSelect(item.schemaName)}
                  >
                    <Check
                      className={cn(
                        "mr-1.5 h-3.5 w-3.5",
                        value === item.schemaName ? "opacity-100" : "opacity-0",
                      )}
                    />
                    <span className="truncate" title={item.schemaName}>
                      {item.schemaName}
                    </span>
                  </CommandItem>
                ))}
              </CommandGroup>
            )}
          </CommandList>
        </Command>
      </PopoverContent>
    </Popover>
  );
}
