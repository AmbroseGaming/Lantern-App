namespace Lantern;

// One copy that still has to be done. Top is the folder it was chosen with, for the activity log.
internal sealed record UnfinishedTop(string Source,string Folder,string Name);
internal sealed record UnfinishedJob(string Source,string Folder,string Name,bool IsFolder,long Size,DateTime Modified,bool Upload,string? Ticket=null,UnfinishedTop? Top=null)
{
    internal static UnfinishedJob Of(FileJob j)=>new(j.Source,j.Folder,j.Name,j.IsFolder,j.Size,j.Modified,j.Upload,j.Ticket,j.Within is {} t?new(t.Source,t.Folder,t.Name):null);
    internal bool Good=>Source!=null&&Folder!=null&&Name!=null&&(Ticket==null||Unfinished.Good(Ticket));
    internal static FileJob[] Jobs(UnfinishedJob[] saved,IFileSide left,IFileSide right,string leftKey,string rightKey,(string Left,string Right)? names)
    {
        var tops=new Dictionary<(UnfinishedTop,bool),FileJob>();
        FileJob Make(string source,string folder,string name,bool isFolder,long size,bool upload)=>new(upload?left:right,upload?right:left,source,folder,name,isFolder,size,upload)
            {Origin=upload?leftKey:rightKey,Between=names is {} n?upload?n:(n.Right,n.Left):null};
        return [..saved.Select(s=>{
            var job=Make(s.Source,s.Folder,s.Name,s.IsFolder,s.Size,s.Upload);
            job.Modified=s.Modified;job.Ticket=s.Ticket;
            if(s.Top is {Source:not null,Folder:not null,Name:not null} t)
            {
                if(!tops.TryGetValue((t,s.Upload),out var top))top=tops[(t,s.Upload)]=Make(t.Source,t.Folder,t.Name,true,0,s.Upload);
                job.Within=top;
            }
            return job;
        })];
    }
}

// The list of unfinished copies, for each two systems. It holds paths and no content.
internal static class UnfinishedCopies
{
    const int Most=20000;
    sealed record Entry(string Left,string Right,UnfinishedJob[] Jobs);
    static Entry[] All(string file)=>[..(Dashboard.ReadJson<Entry[]>(file)??[]).Where(e=>e is {Left:not null,Right:not null,Jobs:not null})];
    internal static UnfinishedJob[] Load(string file,string left,string right)=>
        [..All(file).Where(e=>e.Left==left&&e.Right==right).SelectMany(e=>e.Jobs).Where(j=>j is {Good:true})];
    internal static void Save(string file,string left,string right,UnfinishedJob[] jobs)
    {
        var all=All(file);
        var others=all.Where(e=>e.Left!=left||e.Right!=right).ToArray();
        if(jobs.Length==0&&others.Length==all.Length)return;
        Dashboard.Keep(file,jobs.Length==0?others:[..others,new Entry(left,right,[..jobs.Take(Most)])]);
    }
}
