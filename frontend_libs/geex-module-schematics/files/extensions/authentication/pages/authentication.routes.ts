import { Routes } from "@angular/router";

import { UserLockComponent } from "./lock.page";
import { UserLoginComponent } from "./login.page";
import { UserRegisterComponent } from "./register.page";
import { UserRegisterResultComponent } from "./register-result.page";
import { UserLoginLinkPage } from "./user-login-link.page";

export const authenticationPagesRoutes: Routes = [
  { path: "login", component: UserLoginComponent },
  { path: "user-login-link", component: UserLoginLinkPage },
  { path: "register", component: UserRegisterComponent },
  { path: "register-result", component: UserRegisterResultComponent },
  { path: "lock", component: UserLockComponent },
];
