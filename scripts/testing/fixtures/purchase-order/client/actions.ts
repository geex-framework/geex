  readonly suppliers = signal<SupplierBrief[]>([]);
  readonly status = PurchaseStatus;
  readonly statusLabel = statusLabel;
  readonly permission = AppPermission;
  private searchVersion = 0;
  private selectedSupplier?: SupplierBrief;

  async loadSuppliers(name: string, selectedId?: string) {
    const version = ++this.searchVersion;
    const result = await this.apollo.query({
      query: supplier, variables: { request: { name }, skip: 0, take: 25 }, fetchPolicy: "no-cache",
    }).firstValuePromise();
    const items = (result.data.supplier?.items ?? []).filter((row): row is SupplierBrief => !!row);
    const current = selectedId && !items.some(x => x.id === selectedId)
      ? (await this.apollo.query({ query: supplierById, variables: { id: selectedId } }).firstValuePromise()).data.supplierById
      : undefined;
    if (version !== this.searchVersion) return;
    const id = selectedId ?? this.entityForm?.controls.supplierId.value;
    this.selectedSupplier = current ?? items.find(x => x.id === id) ?? this.suppliers().find(x => x.id === id);
    if (this.selectedSupplier && !items.some(x => x.id === id)) items.unshift(this.selectedSupplier);
    this.suppliers.set(items);
  }

  private editableStatus(status: PurchaseStatus) {
    return status === PurchaseStatus.Draft || status === PurchaseStatus.Rejected;
  }

  get editable() {
    return !this.entity || this.editableStatus(this.entity.status);
  }

  get initiator() {
    return this.entity?.submittedById === geex.authentication.user()?.id;
  }

  get validLines() {
    const lines: PurchaseLineInput[] = this.entityForm?.controls.lines.value ?? [];
    return lines.length > 0 && lines.every(x => x.quantity > 0 && x.unitPrice > 0);
  }

  addLine() {
    const control = this.entityForm!.controls.lines;
    control.setValue([...control.value, { description: "", quantity: 1, unitPrice: 1 }]);
    control.markAsDirty();
  }

  removeLine(index: number) {
    const control = this.entityForm!.controls.lines;
    control.setValue(control.value.filter((_: unknown, i: number) => i !== index));
    control.markAsDirty();
  }

  async transition(action: "submit" | "approve" | "reject" | "withdraw") {
    if (!this.entity || this.dirty || this.saving || this.mutation.pending()) return;
    const item = this.entity, form = this.entityForm;
    const { id } = item;
    const current = () => this.entityForm === form && this.entity?.id === id && !this.dirty && !this.saving;
    const refreshChanged = async () => {
      if (current() && await this.mutation.confirmRefresh() && current()) await this.refresh();
    };
    const revision = await this.revisionForEdit(item, this.editReview.read, refreshChanged);
    if (revision === undefined || !current() || this.entity?.revision !== revision || this.mutation.pending()) return;
    const variables = { request: { id, revision } };
    const result = await ({
      submit: () => this.mutation.run(submitPurchaseOrder, variables, d => d.submitPurchaseOrder?.id === id && d.submitPurchaseOrder.status === PurchaseStatus.Submitted),
      approve: () => this.mutation.run(approvePurchaseOrder, variables, d => d.approvePurchaseOrder?.id === id && d.approvePurchaseOrder.status === PurchaseStatus.Approved),
      reject: () => this.mutation.run(rejectPurchaseOrder, variables, d => d.rejectPurchaseOrder?.id === id && d.rejectPurchaseOrder.status === PurchaseStatus.Rejected),
      withdraw: () => this.mutation.run(withdrawPurchaseOrder, variables, d => d.withdrawPurchaseOrder?.id === id && d.withdrawPurchaseOrder.status === PurchaseStatus.Draft),
    })[action]();
    if (!result) {
      if (this.mutation.conflicted) await refreshChanged();
      return;
    }
    if (!current()) return;
    await this.refresh();
  }
