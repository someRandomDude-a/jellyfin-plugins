using System.Text.Json;
using AccountHub.Api;

namespace AccountHub.Notifications;

public sealed partial class NotificationStore
{
    public PushConfiguration PushSettings()=>Run(c=>{
        var json=Scalar(c,"SELECT json FROM nh_push_settings WHERE id=1");return json is null?new(0,false,"",""):Decrypt<PushConfiguration>(json);
    });
    public void ConfigurePush(long revision,bool enabled,string? subject=null,bool? defaultOn=null,string? consentMessage=null)=>Run(c=>{
        using var tx=c.BeginTransaction(deferred:false);var json=Scalar(c,"SELECT json FROM nh_push_settings WHERE id=1");var current=json is null?WebPush.Create(0,false):Decrypt<PushConfiguration>(json);
        Validation.Require(current.Revision==revision,"Push configuration changed");subject??=current.Subject;
        Validation.Require(!enabled||subject is {Length:>0 and <=512}&&!subject.Any(char.IsControl)&&Uri.TryCreate(subject,UriKind.Absolute,out var contact)&&(contact.Scheme=="https"&&contact.UserInfo.Length==0||contact.Scheme=="mailto"&&System.Net.Mail.MailAddress.TryCreate(subject[7..],out _)),"A mailto: or HTTPS administrator contact is required for Web Push");
        consentMessage??=current.ConsentMessage;Validation.Require(!string.IsNullOrWhiteSpace(consentMessage)&&consentMessage.Length<=1000&&!consentMessage.Any(char.IsControl),"Consent message must contain 1–1000 printable characters");
        var saved=current with{Revision=revision+1,Enabled=enabled,Subject=subject,DefaultOn=defaultOn??current.DefaultOn,ConsentMessage=consentMessage};Execute(c,"INSERT OR REPLACE INTO nh_push_settings VALUES(1,$0)",Encrypt(saved));
        if(!enabled){Execute(c,"DELETE FROM nh_push_jobs WHERE state='pending'");Execute(c,"DELETE FROM nh_push_subscriptions");}tx.Commit();return 0;
    });
    public string SavePush(Guid user,PushSubscription subscription){WebPush.Validate(subscription);return Run(c=>{
        using var tx=c.BeginTransaction(deferred:false);var config=Scalar(c,"SELECT json FROM nh_push_settings WHERE id=1");Validation.Require(config is not null&&Decrypt<PushConfiguration>(config).Enabled,"Web Push is disabled");
        var id=Validation.Hash(subscription.Endpoint);var owner=Scalar(c,"SELECT user_id FROM nh_push_subscriptions WHERE id=$0",id);Validation.Require(owner is null||owner==user.ToString("D"),"Subscription belongs to another account; disable it there first");
        if (owner is not null && Scalar(c, "SELECT json FROM nh_push_subscriptions WHERE id=$0 AND user_id=$1", id, user) is { } saved &&
            Decrypt<PushSubscription>(saved) == subscription) return id;
        Validation.Require(owner is not null||int.Parse(Scalar(c,"SELECT COUNT(*) FROM nh_push_subscriptions WHERE user_id=$0",user)!)<8,"Device limit reached");
        Validation.Require(owner is not null||int.Parse(Scalar(c,"SELECT COUNT(*) FROM nh_push_subscriptions")!)<4000,"Subscription limit reached");
        Execute(c,"INSERT OR REPLACE INTO nh_push_subscriptions VALUES($0,$1,$2)",id,user,Encrypt(subscription));tx.Commit();return id;
    });}
    public PushTarget[] PushTargets(Guid user)=>Run(c=>{using var cmd=Command(c,"SELECT id,json FROM nh_push_subscriptions WHERE user_id=$0",user);using var rows=cmd.ExecuteReader();var result=new List<PushTarget>();while(rows.Read())result.Add(new(rows.GetString(0),user,Decrypt<PushSubscription>(rows.GetString(1))));return result.ToArray();});
    public PushTarget? PushTarget(string id)=>Run(c=>{using var cmd=Command(c,"SELECT user_id,json FROM nh_push_subscriptions WHERE id=$0",id);using var row=cmd.ExecuteReader();return row.Read()?new PushTarget(id,Guid.Parse(row.GetString(0)),Decrypt<PushSubscription>(row.GetString(1))):null;});
    public void RemovePush(Guid user,string id)=>Run(c=>Execute(c,"DELETE FROM nh_push_subscriptions WHERE user_id=$0 AND id=$1",user,id));
    public PushJob[] PushJobs()=>Run(c=>{using var cmd=Command(c,"SELECT id,user_id,notification_id,event_id,attempts FROM nh_push_jobs WHERE state='pending' AND next_at<=$0 ORDER BY next_at LIMIT 20",Now);using var rows=cmd.ExecuteReader();var result=new List<PushJob>();while(rows.Read())result.Add(new(rows.GetString(0),Guid.Parse(rows.GetString(1)),Guid.Parse(rows.GetString(2)),Guid.Parse(rows.GetString(3)),rows.GetInt32(4)));return result.ToArray();});
    public bool ClaimPush(PushJob job)=>Run(c=>Execute(c,"UPDATE nh_push_jobs SET state='claimed',attempts=attempts+1 WHERE id=$0 AND user_id=$1 AND event_id=$2 AND attempts=$3 AND state='pending'",job.Id,job.User,job.EventId,job.Attempts)==1);
    public void DiscardPush(PushJob job)=>Run(c=>Execute(c,"DELETE FROM nh_push_jobs WHERE id=$0 AND event_id=$1 AND attempts=$2 AND state='pending'",job.Id,job.EventId,job.Attempts));
    public bool CompletePush(PushJob job,PushOutcome outcome,TimeSpan? retryAfter=null)=>Run(c=>{
        if(outcome==PushOutcome.Complete)return Execute(c,"DELETE FROM nh_push_jobs WHERE id=$0 AND event_id=$1 AND attempts=$2 AND state='claimed'",job.Id,job.EventId,job.Attempts+1)==1;
        var state=outcome switch{PushOutcome.Uncertain=>"uncertain",PushOutcome.Partial=>"partial",PushOutcome.RateLimited when job.Attempts<2&&!(retryAfter>TimeSpan.FromHours(1))=>"pending",_=>"failed"};
        var error=outcome switch{PushOutcome.Uncertain=>"delivery_uncertain",PushOutcome.Partial=>"push_partial_delivery",PushOutcome.RateLimited=>"rate_limited",_=>"push_rejected"};
        var delay=60L*(1L<<Math.Min(job.Attempts,2))+Random.Shared.Next(0,16);
        if(retryAfter is {} requested&&requested>TimeSpan.Zero&&requested<=TimeSpan.FromHours(1))delay=Math.Max(delay,(long)Math.Ceiling(requested.TotalSeconds));
        return Execute(c,"UPDATE nh_push_jobs SET state=$3,error=$4,next_at=$5 WHERE id=$0 AND event_id=$1 AND attempts=$2 AND state='claimed'",job.Id,job.EventId,job.Attempts+1,state,error,Now+delay)==1;
    });
    public object PushHealth()=>Run(c=>new{
        pending=long.Parse(Scalar(c,"SELECT count(*) FROM nh_push_jobs WHERE state='pending'")!),
        claimedOrNeedsReview=long.Parse(Scalar(c,"SELECT count(*) FROM nh_push_jobs WHERE state IN ('claimed','uncertain','partial')")!),
        failed=long.Parse(Scalar(c,"SELECT count(*) FROM nh_push_jobs WHERE state='failed'")!)
    });
}
