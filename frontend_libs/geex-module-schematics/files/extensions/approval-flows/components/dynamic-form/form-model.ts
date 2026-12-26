import { ApprovalFormFieldType } from "@/gql";

export interface ApprovalUiField {
  key: string;
  name: string;
  type: ApprovalFormFieldType;
  required: boolean;
  options: string[];
  allowEdit?: boolean;
}

export interface ApprovalUiValue {
  key: string;
  values: string[];
}

export const approvalFieldTypes = [
  { value: ApprovalFormFieldType.Text, label: "Text" },
  { value: ApprovalFormFieldType.MultilineText, label: "MultilineText" },
  { value: ApprovalFormFieldType.Select, label: "Select" },
  { value: ApprovalFormFieldType.MultiSelect, label: "MultiSelect" },
  { value: ApprovalFormFieldType.Date, label: "Date" },
  { value: ApprovalFormFieldType.User, label: "User" },
  { value: ApprovalFormFieldType.File, label: "File" },
] as const;

export function cleanFields(fields: ApprovalUiField[], flow: boolean): ApprovalUiField[] {
  return fields.map(field => ({
    key: field.key,
    name: field.name,
    type: field.type,
    required: field.required,
    options: [...field.options],
    ...(flow ? { allowEdit: !!field.allowEdit } : {}),
  }));
}

export function cleanValues(values: ApprovalUiValue[]): ApprovalUiValue[] {
  return values.map(value => ({ key: value.key, values: [...value.values] }));
}
