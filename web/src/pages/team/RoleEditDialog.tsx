import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { isAxiosError } from "axios";
import { toast } from "sonner";
import { api } from "@/lib/api";
import { serverMessage } from "@/lib/error-messages";
import { categoryLabel, permissionLabel } from "@/lib/permission-labels";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { useTranslation } from "react-i18next";

interface TeamRoleDto { id: string; name: string; description?: string | null; isSystem: boolean; permissionCodes: string[]; }
interface PermissionDto { code: string; category: string; description: string; }

export function RoleEditDialog({ teamId, role }: { teamId: string; role?: TeamRoleDto }) {
  const { t } = useTranslation(["common", "team"]);
  const qc = useQueryClient();
  const [open, setOpen] = useState(false);
  const [name, setName] = useState(role?.name ?? "");
  const [description, setDescription] = useState(role?.description ?? "");
  const [codes, setCodes] = useState<string[]>(role?.permissionCodes ?? []);
  const [submitting, setSubmitting] = useState(false);

  const { data: permissions } = useQuery({
    queryKey: ["permissions"],
    queryFn: async () => (await api.get("/permissions")).data as PermissionDto[],
  });

  // 分組鍵用**權限碼的前綴**，不是後端給的 `p.category`：後者是顯示字，一旦它隨語系
  // 改變，鍵也會跟著跑——切一次語系就多出一組分組，而 zh-TW 的測試看不出來
  // （`GanttTab` 的 `UNASSIGNED` 是同一個坑）。前綴的契約在後端 `PermissionCategories`。
  // 分組順序不受影響：兩者都照 `/permissions` 回應的順序首次出現。
  const byCategory = (permissions ?? []).reduce<Record<string, PermissionDto[]>>((acc, p) => {
    const key = p.code.split(".")[0];
    (acc[key] ??= []).push(p);
    return acc;
  }, {});

  const submit = async () => {
    if (!name) { toast.error(t("team:role.name.required")); return; }
    if (submitting) return;
    setSubmitting(true);
    try {
      const payload = { name, description, permissionCodes: codes };
      if (role) await api.put(`/teams/${teamId}/roles/${role.id}`, payload);
      else await api.post(`/teams/${teamId}/roles`, payload);
      await qc.invalidateQueries({ queryKey: ["team-roles", teamId] });
      toast.success(t("common:state.saved"));
      setOpen(false);
    } catch (error) {
      const detail = isAxiosError(error) ? serverMessage(error.response?.data) : null;
      toast.error(detail ? t("common:error.saveDetail", { detail }) : t("common:error.save"));
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogTrigger asChild>
        <Button size="sm">{role ? t("common:action.edit") : t("team:role.create.action")}</Button>
      </DialogTrigger>
      <DialogContent className="max-h-[80vh] overflow-y-auto">
        <DialogHeader><DialogTitle>{role ? t("team:role.edit.title") : t("team:role.create.title")}</DialogTitle></DialogHeader>
        <div className="space-y-4">
          <div className="space-y-1">
            <Label htmlFor="role-name">{t("team:role.name.label")}</Label>
            <Input id="role-name" value={name} onChange={(e) => setName(e.target.value)} />
          </div>
          <div className="space-y-1">
            <Label htmlFor="role-description">{t("team:role.description.label")}</Label>
            <Input id="role-description" value={description} onChange={(e) => setDescription(e.target.value)} />
          </div>
          {Object.entries(byCategory).map(([categoryCode, items]) => (
            <div key={categoryCode} className="space-y-1">
              <Label>{categoryLabel(categoryCode)}</Label>
              <div className="grid gap-2">
                {items.map((p) => (
                  <label key={p.code} className="flex items-center gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={codes.includes(p.code)}
                      onChange={(e) => setCodes((prev) =>
                        e.target.checked ? [...prev, p.code] : prev.filter((c) => c !== p.code))}
                    />
                    <span>{p.code}</span>
                    <span className="text-xs text-muted-foreground">{permissionLabel(p.code)}</span>
                  </label>
                ))}
              </div>
            </div>
          ))}
          <Button className="w-full" onClick={submit}>{t("common:action.save")}</Button>
        </div>
      </DialogContent>
    </Dialog>
  );
}
