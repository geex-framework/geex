import { geex } from "@geexcode/geex-angular";
import { AppPermission, PurchaseStatus, type PurchaseLineInput } from "@/gql";
import { GeexUploadComponent } from "@/modules/blob-storage/components/upload/geex-upload.component";
import { supplier, supplierById, type SupplierBrief } from "@/modules/suppliers/graphql/operations.gql";
import { submitPurchaseOrder, approvePurchaseOrder, rejectPurchaseOrder, withdrawPurchaseOrder } from "../graphql/operations.gql";
import { statusLabel } from "./status";
