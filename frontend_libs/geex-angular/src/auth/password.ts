import SparkMD5 from "spark-md5";

/** Convert the exact user input once at the Identity / Authentication request boundary. */
export function passwordDigest(value: string): string {
  return SparkMD5.hash(value);
}
