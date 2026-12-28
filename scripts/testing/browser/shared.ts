import { CommonModule } from "@angular/common";
import { NgModule } from "@angular/core";
import { FormsModule, ReactiveFormsModule } from "@angular/forms";
import { RouterModule } from "@angular/router";
import { DelonACLModule } from "@delon/acl";
import { STModule } from "@delon/abc/st";
import { NzAlertModule } from "ng-zorro-antd/alert";
import { NzAvatarModule } from "ng-zorro-antd/avatar";
import { NzButtonModule } from "ng-zorro-antd/button";
import { NzCardModule } from "ng-zorro-antd/card";
import { NzCheckboxModule } from "ng-zorro-antd/checkbox";
import { NzCollapseModule } from "ng-zorro-antd/collapse";
import { NzDatePickerModule } from "ng-zorro-antd/date-picker";
import { NzDividerModule } from "ng-zorro-antd/divider";
import { NzFormModule } from "ng-zorro-antd/form";
import { NzGridModule } from "ng-zorro-antd/grid";
import { NzIconModule } from "ng-zorro-antd/icon";
import { NzInputModule } from "ng-zorro-antd/input";
import { NzInputNumberModule } from "ng-zorro-antd/input-number";
import { NzModalModule } from "ng-zorro-antd/modal";
import { NzPopconfirmModule } from "ng-zorro-antd/popconfirm";
import { NzProgressModule } from "ng-zorro-antd/progress";
import { NzSelectModule } from "ng-zorro-antd/select";
import { NzTableModule } from "ng-zorro-antd/table";
import { NzTabsModule } from "ng-zorro-antd/tabs";
import { NzTagModule } from "ng-zorro-antd/tag";
import { NzTimelineModule } from "ng-zorro-antd/timeline";
import { NzToolTipModule } from "ng-zorro-antd/tooltip";
import { NzTreeModule } from "ng-zorro-antd/tree";
import { ListPageLayoutComponent } from "@geexcode/geex-angular";
import { GeexUploadComponent } from "@/modules/blob-storage/components/upload";
import { UserSelectDirective } from "@/modules/identity/directives/user-select.directive";
import { OrgTreeSelectComponent } from "@/modules/identity/widgets/org-tree/org-tree-select.component";

@NgModule({
  declarations: [UserSelectDirective],
  exports: [
    CommonModule, FormsModule, ReactiveFormsModule, RouterModule, DelonACLModule, STModule, ListPageLayoutComponent,
    NzAvatarModule, NzGridModule, NzInputNumberModule, NzPopconfirmModule, NzTableModule, NzToolTipModule, NzTreeModule,
    NzAlertModule, NzButtonModule, NzCardModule, NzCheckboxModule, NzCollapseModule, NzDatePickerModule,
    NzDividerModule, NzFormModule, NzIconModule, NzInputModule, NzModalModule, NzSelectModule, NzTabsModule,
    NzTagModule, NzTimelineModule, NzProgressModule, GeexUploadComponent, OrgTreeSelectComponent, UserSelectDirective,
  ],
})
export class SharedModule {}
