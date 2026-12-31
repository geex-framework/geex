import { Component, computed, inject, OnInit, signal } from "@angular/core";
import { Apollo } from "apollo-angular";
import { firstValueFrom } from "rxjs";
import { GEEX_I18N } from "@geexcode/geex-angular";
import { SharedModule } from "@/shared/shared.module";
import { userPermissionDetails, type userPermissionDetailsResult } from "../../graphql/role.operations.gql";

@Component({
  selector: "app-user-permissions",
  templateUrl: "./user-permissions.component.html",
  standalone: true,
  imports: [SharedModule],
})
export class UserPermissionsComponent implements OnInit {
  userId!: string;
  username!: string;
  readonly I18N = inject(GEEX_I18N);
  private readonly apollo = inject(Apollo);
  private readonly details = signal<userPermissionDetailsResult["userPermissionDetails"]["items"]>([]);
  readonly pending = signal(false);
  readonly failed = signal(false);
  readonly search = signal("");
  readonly granted = signal<boolean | null>(null);
  readonly page = signal(1);
  readonly rows = computed(() => {
    const query = this.search().trim().toLowerCase();
    const granted = this.granted();
    return this.details()
      .filter(item => granted === null || item.granted === granted)
      .map(item => {
        const key = item.permission;
        const group = key.split("_")[0];
        return { ...item, title: this.I18N.permissions.get(key, key), group: this.I18N.permissions.get(group, group) };
      })
      .filter(item => !query || [item.group, item.title, item.permission, ...item.roles.map(role => role.name)]
        .some(text => text.toLowerCase().includes(query)))
      .sort((left, right) => Number(right.granted) - Number(left.granted));
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    if (this.pending()) return;
    this.failed.set(false);
    this.pending.set(true);
    try {
      const { data } = await firstValueFrom(this.apollo.query({
        query: userPermissionDetails, variables: { userId: this.userId }, fetchPolicy: "no-cache",
      }));
      this.details.set(data.userPermissionDetails.items);
    } catch {
      this.failed.set(true);
      this.details.set([]);
    } finally {
      this.pending.set(false);
    }
  }
}
