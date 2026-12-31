type FlowStatusLabels = {
  statusProcessing: string;
  statusFinished: string;
  statusClosed: string;
};

export function flowHeaderStatus(status: string, labels: FlowStatusLabels) {
  switch (status) {
    case "Processing": return { color: "processing", label: labels.statusProcessing };
    case "Finished": return { color: "success", label: labels.statusFinished };
    case "Closed": return { color: "default", label: labels.statusClosed };
    default: return { color: "default", label: status };
  }
}
