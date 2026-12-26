import { loadXlsx, passwordDigest } from "@geexcode/geex-angular";

const headers = [
  ["用户名", "初始密码", "昵称", "手机号", "邮箱", "组织编码", "角色编码"],
  ["Username", "Initial password", "Nickname", "Phone", "Email", "Organization codes", "Role codes"],
];

export function userImportHeaders(language: string): string[] {
  return [...headers[language.toLowerCase().startsWith("zh") ? 0 : 1]];
}

export async function readUserImport(file: File) {
  if (!/\.xlsx$/i.test(file.name)) throw new Error("Expected an XLSX file");
  const xlsx = await loadXlsx();
  const data = new Uint8Array(await file.arrayBuffer());
  if (data[0] !== 0x50 || data[1] !== 0x4b) throw new Error("Invalid XLSX file");
  const workbook = xlsx.read(data, { type: "array" });
  const sheet = workbook.Sheets[workbook.SheetNames[0]];
  if (workbook.SheetNames.length !== 1 || !sheet?.["!ref"]) throw new Error("Expected one worksheet");
  const cells = xlsx.utils.sheet_to_json<string[]>(sheet, {
    header: 1, range: 0, raw: false, defval: "", blankrows: true,
  });
  if (!headers.some(columns => columns.length === cells[0]?.length && columns.every((name, i) => name === cells[0][i]))) {
    throw new Error("Unexpected user import columns");
  }
  const codes = (value: string) => value.split(/[,，]/).map(code => code.trim()).filter(Boolean);
  return cells.slice(1).flatMap((cells, index) => {
    if (!cells.some(value => value.trim())) return [];
    const [username, password, nickname, phoneNumber, email, orgCodes, roleCodes] = cells;
    return [{
      rowNumber: index + 2, username: username.trim(), password: password.trim() ? passwordDigest(password) : "",
      nickname: nickname.trim() || null, phoneNumber: phoneNumber.trim() || null, email: email.trim() || null,
      orgCodes: codes(orgCodes), roleCodes: codes(roleCodes),
    }];
  });
}
