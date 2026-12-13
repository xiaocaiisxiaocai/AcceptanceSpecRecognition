import { http } from "@/utils/http";
import type { ApiResponse } from "./customer";
import type { FileUploadResponse } from "./document";

export interface FileCompareUploadResponse {
  fileA: FileUploadResponse;
  fileB: FileUploadResponse;
}

export interface FileComparePreviewRequest {
  fileIdA: number;
  fileIdB: number;
  includeUnchanged?: boolean;
}

export interface FileCompareRequestOptions {
  signal?: AbortSignal;
}

export interface FileCompareLocation {
  documentType: string;
  tableIndex?: number;
  sheetName?: string;
  rowIndex?: number;
  columnIndex?: number;
  address?: string;
}

export interface FileCompareDiffItem {
  diffType: "Unchanged" | "Added" | "Removed" | "Modified";
  location: FileCompareLocation;
  originalText?: string;
  currentText?: string;
  displayLocation?: string;
}

export interface FileCompareHunkLine {
  lineType: "Context" | "Add" | "Remove";
  itemIndex: number;
  changeGroupId?: string;
  displayLocation?: string;
  originalText?: string;
  currentText?: string;
}

export interface FileCompareHunk {
  startItemIndex: number;
  endItemIndex: number;
  rangeText?: string;
  lines: FileCompareHunkLine[];
}

export interface FileComparePreviewResponse {
  fileType: number;
  items: FileCompareDiffItem[];
  hunks: FileCompareHunk[];
  addedCount: number;
  removedCount: number;
  modifiedCount: number;
  unchangedCount: number;
  totalCount: number;
}

const baseUrl = "/api/file-compare";

// 全局默认超时仅 10 秒；上传、对比预览与导出需要更长时间。
const uploadRequestTimeout = 120000;
const compareRequestTimeout = 300000;

export const uploadCompareFiles = (
  fileA: File,
  fileB: File,
  options?: FileCompareRequestOptions
) => {
  const form = new FormData();
  form.append("fileA", fileA);
  form.append("fileB", fileB);
  return http.request<ApiResponse<FileCompareUploadResponse>>(
    "post",
    `${baseUrl}/upload`,
    {
      data: form,
      headers: {
        "Content-Type": "multipart/form-data"
      },
      timeout: uploadRequestTimeout,
      signal: options?.signal
    }
  );
};

export const previewCompare = (
  data: FileComparePreviewRequest,
  options?: FileCompareRequestOptions
) => {
  return http.request<ApiResponse<FileComparePreviewResponse>>(
    "post",
    `${baseUrl}/preview`,
    {
      data,
      timeout: compareRequestTimeout,
      signal: options?.signal
    }
  );
};

export const downloadCompare = (data: FileComparePreviewRequest) => {
  return http.request<Blob>("post", `${baseUrl}/download`, {
    data,
    responseType: "blob",
    timeout: compareRequestTimeout
  });
};
