import { useCallback } from "react";
import { formatTimestampDate } from "@/lib/format";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import {
  useUsers,
  useCreateUser,
  useUpdateUser,
  useDeleteUser,
  useResetUserPassword,
} from "@/hooks/useUsers";
import { useAuth } from "@/hooks/useAuth";
import { usePageTitle } from "@/hooks/usePageTitle";
import { useOpenNewItem } from "@/hooks/useOpenNewItem";
import { useServerPagination } from "@/hooks/useServerPagination";
import { useServerSort } from "@/hooks/useServerSort";
import { useListKeyboardNav } from "@/hooks/useListKeyboardNav";
import { useDialogState } from "@/hooks/useDialogState";
import { Button } from "@/components/ui/button";
import { Icon, PageHead } from "@/components/primitives";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { PasswordInput } from "@/components/ui/password-input";
import { Badge } from "@/components/ui/badge";
import { Spinner } from "@/components/ui/spinner";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { TableSkeleton } from "@/components/ui/table-skeleton";
import { SortableTableHead } from "@/components/SortableTableHead";
import { Pagination } from "@/components/Pagination";
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogDescription,
} from "@/components/ui/dialog";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Combobox } from "@/components/ui/combobox";
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@/components/ui/form";
import { Pencil } from "lucide-react";

const ROLE_OPTIONS = [
  { value: "Admin", label: "Admin" },
  { value: "User", label: "User" },
];

const createUserSchema = z.object({
  email: z.string().email("Please enter a valid email address"),
  password: z.string().min(8, "Password must be at least 8 characters"),
  role: z.string().min(1, "Role is required"),
  firstName: z.string().optional(),
  lastName: z.string().optional(),
});

type CreateUserFormValues = z.infer<typeof createUserSchema>;

const editUserSchema = z.object({
  email: z.string().email("Please enter a valid email address"),
  roles: z.array(z.string()).min(1, "Select at least one role"),
  isDisabled: z.boolean(),
  firstName: z.string().optional(),
  lastName: z.string().optional(),
});

type EditUserFormValues = z.infer<typeof editUserSchema>;

const resetPasswordSchema = z.object({
  newPassword: z.string().min(8, "Password must be at least 8 characters"),
});

type ResetPasswordFormValues = z.infer<typeof resetPasswordSchema>;

type AdminUsersDialog =
  | { kind: "create" }
  | {
      kind: "edit";
      user: {
        id: string;
        email: string;
        firstName?: string | null;
        lastName?: string | null;
        roles: string[];
        isDisabled: boolean;
      };
    }
  | { kind: "resetPassword"; userId: string }
  | { kind: "deactivate"; user: { id: string; email: string } };

export function AdminUsers() {
  usePageTitle("User Management");
  const { user: currentUser } = useAuth();

  const { sortBy, sortDirection, toggleSort } = useServerSort({ defaultSortBy: "email", defaultSortDirection: "asc" });
  const { offset, limit, currentPage, pageSize, totalPages, setPage, setPageSize, resetPage } = useServerPagination({ tableId: "admin-users", defaultPageSize: 25, sortBy, sortDirection });
  const { data: usersData, total: serverTotal, isLoading } = useUsers(offset, limit, sortBy, sortDirection);

  const handleSort = useCallback((column: string) => {
    toggleSort(column);
    resetPage();
  }, [toggleSort, resetPage]);

  const createUser = useCreateUser();
  const updateUser = useUpdateUser(currentUser?.userId);
  const deleteUser = useDeleteUser();
  const resetPassword = useResetUserPassword();

  const { dialog, open: openDialog, close: closeDialog } =
    useDialogState<AdminUsersDialog>();
  const editUser = dialog?.kind === "edit" ? dialog.user : null;
  const resetUserId = dialog?.kind === "resetPassword" ? dialog.userId : null;
  const deactivateUser = dialog?.kind === "deactivate" ? dialog.user : null;

  const openCreate = useCallback(
    () => openDialog({ kind: "create" }),
    [openDialog],
  );
  useOpenNewItem(openCreate);

  const items = usersData ?? [];

  const listItems = items.map((u) => ({ id: u.id }));
  const { focusedId, setFocusedIndex, tableRef, containerProps, getRowProps } = useListKeyboardNav({
    items: listItems,
    getId: (u) => u.id,
    listId: "admin-users",
    enabled: listItems.length > 0,
  });

  const createForm = useForm<CreateUserFormValues>({
    resolver: zodResolver(createUserSchema),
    defaultValues: {
      email: "",
      password: "",
      role: "User",
      firstName: "",
      lastName: "",
    },
  });

  const editForm = useForm<EditUserFormValues>({
    resolver: zodResolver(editUserSchema),
  });

  const resetForm = useForm<ResetPasswordFormValues>({
    resolver: zodResolver(resetPasswordSchema),
    defaultValues: { newPassword: "" },
  });

  async function onCreateSubmit(values: CreateUserFormValues) {
    await createUser.mutateAsync({
      email: values.email,
      password: values.password,
      role: values.role,
      firstName: values.firstName || null,
      lastName: values.lastName || null,
    });
    closeDialog("create");
    createForm.reset();
  }

  async function onEditSubmit(values: EditUserFormValues) {
    if (!editUser) return;
    await updateUser.mutateAsync({
      userId: editUser.id,
      body: {
        email: values.email,
        isDisabled: values.isDisabled,
        firstName: values.firstName || null,
        lastName: values.lastName || null,
      },
      addRoles: values.roles.filter((role) => !editUser.roles.includes(role)),
      removeRoles: editUser.roles.filter((role) => !values.roles.includes(role)),
    });
    closeDialog("edit");
  }

  async function onResetSubmit(values: ResetPasswordFormValues) {
    if (!resetUserId) return;
    await resetPassword.mutateAsync({
      userId: resetUserId,
      newPassword: values.newPassword,
    });
    closeDialog("resetPassword");
    resetForm.reset();
  }

  function openEdit(user: (typeof items)[0]) {
    // Opening is ignored while another dialog is open; leave its form alone too.
    if (dialog !== null) return;
    const roles = user.roles.length > 0 ? [...user.roles] : ["User"];
    openDialog({
      kind: "edit",
      user: {
        id: user.id,
        email: user.email,
        firstName: user.firstName,
        lastName: user.lastName,
        roles,
        isDisabled: user.isDisabled ?? false,
      },
    });
    editForm.reset({
      email: user.email,
      roles,
      isDisabled: user.isDisabled,
      firstName: user.firstName ?? "",
      lastName: user.lastName ?? "",
    });
  }

  return (
    <>
      <PageHead
        title="Users"
        actions={
          <button
            type="button"
            className="btn primary"
            onClick={openCreate}
          >
            <Icon.Plus /> New user
          </button>
        }
      />
      <div className="space-y-6">

      {isLoading && <TableSkeleton rows={5} columns={7} />}

      {!isLoading && items.length === 0 && (
        <div className="py-12 text-center text-muted-foreground">
          No users found.
        </div>
      )}

      {!isLoading && items.length > 0 && (
        <>
          <Pagination
            currentPage={currentPage}
            totalItems={serverTotal}
            pageSize={pageSize}
            totalPages={totalPages(serverTotal)}
            onPageChange={(page) => setPage(page, serverTotal)}
            onPageSizeChange={setPageSize}
          />
          <div className="rounded-md border" ref={tableRef} {...containerProps}>
            <Table>
              <TableHeader>
                <TableRow>
                  <SortableTableHead column="firstName" label="Name" currentSortBy={sortBy} currentSortDirection={sortDirection} onToggleSort={handleSort} />
                  <SortableTableHead column="email" label="Email" currentSortBy={sortBy} currentSortDirection={sortDirection} onToggleSort={handleSort} />
                  <TableHead>Role</TableHead>
                  <TableHead>Status</TableHead>
                  <SortableTableHead column="createdAt" label="Created" currentSortBy={sortBy} currentSortDirection={sortDirection} onToggleSort={handleSort} />
                  <TableHead>Last Login</TableHead>
                  <TableHead className="w-[200px]">Actions</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {items.map((user, index) => {
                  const isSelf = currentUser?.email === user.email;
                  const name =
                    [user.firstName, user.lastName]
                      .filter(Boolean)
                      .join(" ") || "-";
                  return (
                    <TableRow
                      key={user.id}
                      {...getRowProps(user.id)}
                      className={`cursor-pointer ${focusedId === user.id ? "bg-accent" : ""}`}
                      onClick={(e) => {
                        if (
                          (e.target as HTMLElement).closest(
                            "button, input, a, [role='button']",
                          )
                        )
                          return;
                        setFocusedIndex(index);
                      }}
                    >
                      <TableCell className="font-medium">{name}</TableCell>
                      <TableCell>{user.email}</TableCell>
                      <TableCell>
                        {user.roles.map((role) => (
                          <Badge
                            key={role}
                            variant={
                              role === "Admin" ? "default" : "secondary"
                            }
                            className="mr-1"
                          >
                            {role}
                          </Badge>
                        ))}
                      </TableCell>
                      <TableCell>
                        <Badge
                          variant={user.isDisabled ? "destructive" : "outline"}
                        >
                          {user.isDisabled ? "Disabled" : "Active"}
                        </Badge>
                      </TableCell>
                      <TableCell>
                        {formatTimestampDate(user.createdAt, "-")}
                      </TableCell>
                      <TableCell>
                        {formatTimestampDate(user.lastLoginAt, "-")}
                      </TableCell>
                      <TableCell>
                        <div className="flex items-center gap-1">
                          <Button
                            variant="outline"
                            size="icon-sm"
                            aria-label="Edit"
                            onClick={() => openEdit(user)}
                          >
                            <Pencil className="h-4 w-4" />
                          </Button>
                          <Button
                            variant="outline"
                            size="sm"
                            onClick={() =>
                              openDialog({ kind: "resetPassword", userId: user.id })
                            }
                          >
                            Reset PW
                          </Button>
                          <Button
                            variant="destructive"
                            size="sm"
                            disabled={isSelf || user.isDisabled}
                            onClick={() =>
                              openDialog({
                                kind: "deactivate",
                                user: { id: user.id, email: user.email },
                              })
                            }
                          >
                            Disable
                          </Button>
                        </div>
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          </div>

          <Pagination
            currentPage={currentPage}
            totalItems={serverTotal}
            pageSize={pageSize}
            totalPages={totalPages(serverTotal)}
            onPageChange={(page) => setPage(page, serverTotal)}
            onPageSizeChange={setPageSize}
          />
        </>
      )}

      {/* Create User Dialog */}
      <Dialog
        open={dialog?.kind === "create"}
        onOpenChange={(open) => {
          if (!open) closeDialog("create");
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>New user</DialogTitle>
            <DialogDescription>
              They must change their password on first login.
            </DialogDescription>
          </DialogHeader>
          <Form {...createForm}>
            <form
              onSubmit={createForm.handleSubmit(onCreateSubmit)}
              className="space-y-4"
            >
              {/* flex-wrap + per-field min-w: fields keep their gap and a
                  usable width, and drop to the next row instead of being
                  crushed together when the dialog is narrow. */}
              <div className="flex flex-wrap gap-4">
                <FormField
                  control={createForm.control}
                  name="firstName"
                  render={({ field }) => (
                    <FormItem className="min-w-[180px] flex-1">
                      <FormLabel>First Name</FormLabel>
                      <FormControl>
                        <Input placeholder="John" {...field} />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                <FormField
                  control={createForm.control}
                  name="lastName"
                  render={({ field }) => (
                    <FormItem className="min-w-[180px] flex-1">
                      <FormLabel>Last Name</FormLabel>
                      <FormControl>
                        <Input placeholder="Doe" {...field} />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
              </div>
              <FormField
                control={createForm.control}
                name="email"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel required>Email</FormLabel>
                    <FormControl>
                      <Input
                        type="email"
                        placeholder="name@example.com"
                        {...field}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <FormField
                control={createForm.control}
                name="password"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel required>Password</FormLabel>
                    <FormControl>
                      <PasswordInput
                        placeholder="At least 8 characters"
                        {...field}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <FormField
                control={createForm.control}
                name="role"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel required>Role</FormLabel>
                    <FormControl>
                      <Combobox
                        options={ROLE_OPTIONS}
                        value={field.value}
                        onValueChange={field.onChange}
                        placeholder="Select a role..."
                        searchPlaceholder="Search roles..."
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <DialogFooter>
                <Button
                  type="submit"
                  disabled={createForm.formState.isSubmitting}
                >
                  {createForm.formState.isSubmitting && <Spinner size="sm" />}
                  {createForm.formState.isSubmitting
                    ? "Creating…"
                    : "New user"}
                </Button>
              </DialogFooter>
            </form>
          </Form>
        </DialogContent>
      </Dialog>

      {/* Edit User Dialog */}
      <Dialog open={!!editUser} onOpenChange={() => closeDialog("edit")}>
        <DialogContent aria-describedby={undefined}>
          <DialogHeader>
            <DialogTitle>Edit User</DialogTitle>
          </DialogHeader>
          <Form {...editForm}>
            <form
              onSubmit={editForm.handleSubmit(onEditSubmit)}
              className="space-y-4"
            >
              {/* flex-wrap + per-field min-w: fields keep their gap and a
                  usable width, and drop to the next row instead of being
                  crushed together when the dialog is narrow. */}
              <div className="flex flex-wrap gap-4">
                <FormField
                  control={editForm.control}
                  name="firstName"
                  render={({ field }) => (
                    <FormItem className="min-w-[180px] flex-1">
                      <FormLabel>First Name</FormLabel>
                      <FormControl>
                        <Input placeholder="John" {...field} />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                <FormField
                  control={editForm.control}
                  name="lastName"
                  render={({ field }) => (
                    <FormItem className="min-w-[180px] flex-1">
                      <FormLabel>Last Name</FormLabel>
                      <FormControl>
                        <Input placeholder="Doe" {...field} />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
              </div>
              <FormField
                control={editForm.control}
                name="email"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel required>Email</FormLabel>
                    <FormControl>
                      <Input type="email" {...field} />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <FormField
                control={editForm.control}
                name="roles"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel required>Roles</FormLabel>
                    <div className="flex gap-6">
                      {ROLE_OPTIONS.map((option) => (
                        <label
                          key={option.value}
                          className="flex items-center gap-2 text-sm"
                        >
                          <Checkbox
                            checked={field.value.includes(option.value)}
                            onCheckedChange={(checked) =>
                              field.onChange(
                                checked === true
                                  ? [...field.value, option.value]
                                  : field.value.filter(
                                      (role) => role !== option.value,
                                    ),
                              )
                            }
                          />
                          {option.label}
                        </label>
                      ))}
                    </div>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <FormField
                control={editForm.control}
                name="isDisabled"
                render={({ field }) => (
                  <FormItem>
                    <div className="flex items-center gap-3">
                      <FormControl>
                        <Checkbox
                          checked={field.value}
                          onCheckedChange={field.onChange}
                        />
                      </FormControl>
                      <FormLabel>Account Disabled</FormLabel>
                    </div>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <DialogFooter>
                <Button
                  type="submit"
                  disabled={editForm.formState.isSubmitting}
                >
                  {editForm.formState.isSubmitting && <Spinner size="sm" />}
                  {editForm.formState.isSubmitting
                    ? "Saving..."
                    : "Save Changes"}
                </Button>
              </DialogFooter>
            </form>
          </Form>
        </DialogContent>
      </Dialog>

      {/* Reset Password Dialog */}
      <Dialog
        open={!!resetUserId}
        onOpenChange={() => {
          closeDialog("resetPassword");
          resetForm.reset();
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Reset Password</DialogTitle>
            <DialogDescription>
              They must change this password on their next login.
            </DialogDescription>
          </DialogHeader>
          <Form {...resetForm}>
            <form
              onSubmit={resetForm.handleSubmit(onResetSubmit)}
              className="space-y-4"
            >
              <FormField
                control={resetForm.control}
                name="newPassword"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel required>New Password</FormLabel>
                    <FormControl>
                      <PasswordInput
                        placeholder="At least 8 characters"
                        {...field}
                      />
                    </FormControl>
                    <FormMessage />
                  </FormItem>
                )}
              />
              <DialogFooter>
                <Button
                  type="submit"
                  disabled={resetForm.formState.isSubmitting}
                >
                  {resetForm.formState.isSubmitting && <Spinner size="sm" />}
                  {resetForm.formState.isSubmitting
                    ? "Resetting..."
                    : "Reset Password"}
                </Button>
              </DialogFooter>
            </form>
          </Form>
        </DialogContent>
      </Dialog>

      {/* Deactivate Confirmation */}
      <AlertDialog
        open={!!deactivateUser}
        onOpenChange={() => closeDialog("deactivate")}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Deactivate User</AlertDialogTitle>
            <AlertDialogDescription>
              Are you sure you want to deactivate{" "}
              <span className="font-semibold">{deactivateUser?.email}</span>?
              They will no longer be able to log in.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              onClick={async () => {
                if (deactivateUser) {
                  await deleteUser.mutateAsync(deactivateUser.id);
                  closeDialog("deactivate");
                }
              }}
            >
              {deleteUser.isPending && <Spinner size="sm" />}
              Deactivate
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
    </>
  );
}
